using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.FlimmerTools.Services;

/// <summary>One start of a tool.</summary>
public sealed class Run
{
    private const int MaxBuffer = 4 * 1024 * 1024;
    private readonly object _lock = new();
    private byte[] _buf = new byte[64 * 1024];
    private int _len;
    private long _base;
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Gets the run id.</summary>
    public string Id { get; init; } = string.Empty;

    /// <summary>Gets the tool's file name.</summary>
    public string ToolId { get; init; } = string.Empty;

    /// <summary>Gets the tool's display name.</summary>
    public string ToolName { get; init; } = string.Empty;

    /// <summary>Gets what was typed into the input field.</summary>
    public string Input { get; init; } = string.Empty;

    /// <summary>Gets the target folder's name.</summary>
    public string TargetName { get; init; } = string.Empty;

    /// <summary>Gets the target folder.</summary>
    public string TargetPath { get; init; } = string.Empty;

    /// <summary>Gets the start time (UTC).</summary>
    public DateTime Started { get; init; }

    /// <summary>Gets or sets the end time (UTC).</summary>
    public DateTime? Ended { get; set; }

    /// <summary>Gets or sets the exit code.</summary>
    public int? ExitCode { get; set; }

    /// <summary>Gets or sets the state: running, done, failed, stopped, error.</summary>
    public string State { get; set; } = "running";

    /// <summary>Gets or sets the console mode (ConPTY, PTY, Pipes).</summary>
    public string Mode { get; set; } = string.Empty;

    /// <summary>Gets or sets a start error.</summary>
    public string? Error { get; set; }

    /// <summary>Gets the secret in the web interface address.</summary>
    public string WebSecret { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    /// <summary>Gets or sets the port of the program's web interface that is shown.</summary>
    public int? WebPort { get; set; }

    /// <summary>Gets or sets a value indicating whether the user pressed stop.</summary>
    public bool StopRequested { get; set; }

    internal ITerminalProcess? Process { get; set; }

    /// <summary>Gets or sets the catch folder watched for this run (null = none).</summary>
    internal string? CatchPath { get; set; }

    /// <summary>Gets or sets what was in the catch folder when the run started.</summary>
    internal HashSet<string>? CatchBefore { get; set; }

    /// <summary>Gets the absolute offset after the last byte of output.</summary>
    public long End
    {
        get
        {
            lock (_lock)
            {
                return _base + _len;
            }
        }
    }

    internal void Append(byte[] data, int count)
    {
        TaskCompletionSource signal;
        lock (_lock)
        {
            if (_len + count > _buf.Length)
            {
                var need = _len + count;
                if (need > MaxBuffer)
                {
                    // keep the newest half
                    var keep = Math.Min(_len, (MaxBuffer / 2) - Math.Min(count, MaxBuffer / 2));
                    var drop = _len - keep;
                    Buffer.BlockCopy(_buf, drop, _buf, 0, keep);
                    _base += drop;
                    _len = keep;
                    need = _len + count;
                }

                if (need > _buf.Length)
                {
                    var nb = new byte[Math.Min(MaxBuffer, Math.Max(need, _buf.Length * 2))];
                    Buffer.BlockCopy(_buf, 0, nb, 0, _len);
                    _buf = nb;
                }
            }

            var c = Math.Min(count, _buf.Length - _len);
            Buffer.BlockCopy(data, count - c, _buf, _len, c);
            _base += count - c;
            _len += c;
            signal = _changed;
            _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        signal.TrySetResult();
    }

    internal void AppendText(string text)
    {
        var b = Encoding.UTF8.GetBytes(text);
        Append(b, b.Length);
    }

    internal void Wake()
    {
        TaskCompletionSource signal;
        lock (_lock)
        {
            signal = _changed;
            _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        signal.TrySetResult();
    }

    /// <summary>Gets output from an offset; waits for new output while the run is running.</summary>
    /// <param name="from">Absolute offset.</param>
    /// <param name="wait">Longest wait.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Start offset actually returned, bytes.</returns>
    internal async Task<(long From, byte[] Data)> ReadAsync(long from, TimeSpan wait, CancellationToken ct)
    {
        Task changed;
        lock (_lock)
        {
            var r = Slice(from);
            if (r.Data.Length > 0 || State != "running" || wait <= TimeSpan.Zero)
            {
                return r;
            }

            changed = _changed.Task;
        }

        await Task.WhenAny(changed, Task.Delay(wait, ct)).ConfigureAwait(false);
        lock (_lock)
        {
            return Slice(from);
        }
    }

    private (long From, byte[] Data) Slice(long from)
    {
        if (from < _base)
        {
            from = _base;
        }

        var start = (int)Math.Min(from - _base, _len);
        var count = Math.Min(_len - start, 256 * 1024);
        return (_base + start, _buf.AsSpan(start, count).ToArray());
    }
}

/// <summary>Starts tools and keeps their runs.</summary>
public sealed class RunManager : IDisposable
{
    private const int KeepRuns = 40;
    private readonly ToolScanner _scanner;
    private readonly ILibraryManager _library;
    private readonly IMediaEncoder _encoder;
    private readonly ILogger<RunManager> _logger;
    private readonly List<Run> _runs = new();
    private readonly object _lock = new();
    private int _scanQueued;

    /// <summary>Initializes a new instance of the <see cref="RunManager"/> class.</summary>
    /// <param name="scanner">Tool scanner.</param>
    /// <param name="library">Library manager.</param>
    /// <param name="encoder">Jellyfin's media encoder (for the path of its own ffmpeg).</param>
    /// <param name="logger">Logger.</param>
    public RunManager(ToolScanner scanner, ILibraryManager library, IMediaEncoder encoder, ILogger<RunManager> logger)
    {
        _scanner = scanner;
        _library = library;
        _encoder = encoder;
        _logger = logger;
    }

    /// <summary>
    /// Finds the ffmpeg and ffprobe Jellyfin itself uses (its own setting, wherever it lies: other disk, custom path),
    /// with the usual jellyfin-ffmpeg place as a fallback.
    /// </summary>
    /// <returns>Full paths or null.</returns>
    public (string? Ffmpeg, string? Ffprobe) JellyfinFfmpeg()
    {
        string? enc = null, probe = null;
        try
        {
            enc = _encoder.EncoderPath;
            probe = _encoder.ProbePath;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Werkzeuge: could not read Jellyfin's ffmpeg path");
        }

        var exeName = ToolScanner.IsWindows ? ".exe" : string.Empty;
        var ffmpeg = FirstFile(enc, ToolScanner.IsWindows ? null : "/usr/lib/jellyfin-ffmpeg/ffmpeg");
        var ffprobe = FirstFile(probe, ffmpeg == null ? null : Path.Combine(Path.GetDirectoryName(ffmpeg) ?? string.Empty, "ffprobe" + exeName));
        return (ffmpeg, ffprobe);
    }

    /// <summary>The ffmpeg a started program finds under the name "ffmpeg": an own one in the PATH wins, else Jellyfin's.</summary>
    /// <returns>Path and where it comes from ("system" or "jellyfin"), or nulls.</returns>
    public (string? Path, string? Source) FfmpegForTools()
    {
        var own = ToolScanner.FindProgram(new[] { "ffmpeg" });
        if (own != null)
        {
            return (own, "system");
        }

        var (ffmpeg, _) = JellyfinFfmpeg();
        return ffmpeg != null && IsNamedFfmpeg(ffmpeg) ? (ffmpeg, "jellyfin") : (null, null);
    }

    private static string? FirstFile(params string?[] paths)
    {
        foreach (var p in paths)
        {
            if (!string.IsNullOrWhiteSpace(p) && File.Exists(p))
            {
                return p;
            }
        }

        return null;
    }

    private static bool IsNamedFfmpeg(string path)
        => string.Equals(Path.GetFileNameWithoutExtension(path), "ffmpeg", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Gives a program Jellyfin's ffmpeg: FLIMMER_FFMPEG / FLIMMER_FFPROBE always, and its folder at the END of PATH,
    /// so programs that call plain "ffmpeg" (yt-dlp, …) find it. An ffmpeg installed on the system keeps priority.
    /// </summary>
    private void AddFfmpeg(Dictionary<string, string> env)
    {
        var (ffmpeg, ffprobe) = JellyfinFfmpeg();
        if (ffmpeg == null)
        {
            return;
        }

        env["FLIMMER_FFMPEG"] = ffmpeg;
        if (ffprobe != null)
        {
            env["FLIMMER_FFPROBE"] = ffprobe;
        }

        var dir = Path.GetDirectoryName(ffmpeg);
        if (string.IsNullOrEmpty(dir) || !IsNamedFfmpeg(ffmpeg))
        {
            return;
        }

        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var cmp = ToolScanner.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var known = path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Any(p => string.Equals(p.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), cmp));
        if (!known)
        {
            env["PATH"] = path.Length == 0 ? dir : path + Path.PathSeparator + dir;
        }
    }

    /// <summary>Gets all runs, newest first.</summary>
    /// <returns>Runs.</returns>
    public IReadOnlyList<Run> List()
    {
        lock (_lock)
        {
            return _runs.OrderByDescending(r => r.Started).ToList();
        }
    }

    /// <summary>Finds a run.</summary>
    /// <param name="id">Run id.</param>
    /// <returns>Run or null.</returns>
    public Run? Get(string id)
    {
        lock (_lock)
        {
            return _runs.FirstOrDefault(r => r.Id == id);
        }
    }

    /// <summary>Starts a tool.</summary>
    /// <param name="toolId">Tool file name.</param>
    /// <param name="input">User input (arguments).</param>
    /// <param name="targetIndex">Index of the target folder in the settings.</param>
    /// <param name="cols">Console width.</param>
    /// <param name="rows">Console height.</param>
    /// <returns>The run.</returns>
    public Run Start(string toolId, string? input, int targetIndex, int cols, int rows)
    {
        var tool = _scanner.Find(toolId) ?? throw new ArgumentException("Werkzeug nicht gefunden: " + toolId);
        if (tool.Problem != null)
        {
            throw new ArgumentException(tool.Problem);
        }

        var targets = Plugin.Instance?.Configuration.Targets ?? Array.Empty<Configuration.TargetFolder>();
        if (targetIndex < 0 || targetIndex >= targets.Length || string.IsNullOrWhiteSpace(targets[targetIndex].Path))
        {
            throw new ArgumentException("Bitte zuerst einen Zielordner wählen (Einstellungen → Zielordner).");
        }

        var target = targets[targetIndex];
        var targetPath = target.Path.Trim();
        Directory.CreateDirectory(targetPath);

        input ??= string.Empty;
        var userArgs = Args.Split(input).Select(a => a.Replace("{ziel}", targetPath, StringComparison.OrdinalIgnoreCase)).ToList();
        var args = new List<string>(tool.PreArgs);
        if (tool.IsBatch)
        {
            args.Add(tool.Path);
        }

        args.AddRange(userArgs);

        cols = Math.Clamp(cols <= 0 ? 120 : cols, 20, 500);
        rows = Math.Clamp(rows <= 0 ? 32 : rows, 5, 200);
        var env = new Dictionary<string, string>
        {
            ["FLIMMER_ZIEL"] = targetPath,
            ["FLIMMER_WERKZEUG"] = tool.Path,
            ["TERM"] = "xterm-256color",
            ["COLORTERM"] = "truecolor",
            ["COLUMNS"] = cols.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["LINES"] = rows.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["PYTHONUNBUFFERED"] = "1",
            ["PYTHONIOENCODING"] = "utf-8",
            ["FORCE_COLOR"] = "1"
        };
        if (!ToolScanner.IsWindows && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("LANG")))
        {
            env["LANG"] = "C.UTF-8";
        }

        AddFfmpeg(env);

        // catch folder: programs that save into their own folder (e.g. ~/Downloads) instead of the folder they run in
        string? catchPath = CatchFolderMover.Effective(Plugin.Instance?.Configuration);
        HashSet<string>? catchBefore = null;
        if (catchPath != null && !CatchFolderMover.IsInside(catchPath, targetPath))
        {
            try
            {
                catchBefore = CatchFolderMover.Snapshot(catchPath);
                if (catchBefore == null)
                {
                    _logger.LogWarning("Werkzeuge: catch folder {Folder} has too many files to watch", catchPath);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Werkzeuge: cannot read the catch folder {Folder}", catchPath);
            }
        }

        if (catchBefore != null)
        {
            env["FLIMMER_AUFFANG"] = catchPath!;
        }

        var run = new Run
        {
            Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant(),
            ToolId = tool.Id,
            ToolName = tool.Name,
            Input = input,
            TargetName = target.Name,
            TargetPath = targetPath,
            Started = DateTime.UtcNow,
            CatchPath = catchBefore != null ? catchPath : null,
            CatchBefore = catchBefore
        };

        lock (_lock)
        {
            _runs.Add(run);
            var old = _runs.Where(r => r.State != "running").OrderByDescending(r => r.Started).Skip(KeepRuns).ToList();
            foreach (var r in old)
            {
                _runs.Remove(r);
            }
        }

        try
        {
            var start = new TerminalStart { Exe = tool.Exe, Args = args, Cwd = targetPath, Env = env, Cols = cols, Rows = rows, IsBatch = tool.IsBatch };
            var proc = TerminalFactory.Start(start, run.Append, _logger);
            run.Process = proc;
            run.Mode = proc.Mode;
            _logger.LogInformation("Werkzeuge: started {Tool} (pid {Pid}, {Mode}) in {Target}", tool.Id, proc.Pid, proc.Mode, targetPath);
            _ = WatchAsync(run, proc);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Werkzeuge: could not start {Tool}", tool.Id);
            run.State = "error";
            run.Error = ex.Message;
            run.Ended = DateTime.UtcNow;
            run.AppendText("\r\n\u001b[31mKonnte nicht gestartet werden: " + ex.Message + "\u001b[0m\r\n");
        }

        return run;
    }

    private async Task WatchAsync(Run run, ITerminalProcess proc)
    {
        int code;
        try
        {
            code = await proc.Completion.ConfigureAwait(false);
        }
        catch (Exception)
        {
            code = -1;
        }

        run.ExitCode = code;
        var final = run.StopRequested ? "stopped" : code == 0 ? "done" : "failed";
        run.Process = null; // no input or stop while files are moved
        if (final != "stopped" && run.CatchPath != null && run.CatchBefore != null)
        {
            try
            {
                await MoveCaughtFilesAsync(run).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Werkzeuge: moving files from the catch folder failed");
                run.AppendText("\r\n\u001b[31m[Auffangordner: " + ex.Message + "]\u001b[0m\r\n");
            }
        }

        run.Ended = DateTime.UtcNow;
        run.State = final;
        var text = run.State switch
        {
            "stopped" => "\r\n\u001b[33m[Gestoppt]\u001b[0m\r\n",
            "done" => "\r\n\u001b[32m[Fertig]\u001b[0m\r\n",
            _ => "\r\n\u001b[31m[Beendet mit Code " + code + "]\u001b[0m\r\n"
        };
        run.AppendText(text);
        run.Wake();
        proc.Dispose();
        _logger.LogInformation("Werkzeuge: {Tool} ended with {Code} ({State})", run.ToolId, code, run.State);
        if (run.State != "stopped")
        {
            QueueLibraryScan(run.TargetPath);
        }
    }

    /// <summary>Moves what the program saved into the catch folder during the run into the target folder.</summary>
    /// <param name="run">The run that just ended.</param>
    /// <returns>A task.</returns>
    private async Task MoveCaughtFilesAsync(Run run)
    {
        var folder = run.CatchPath!;
        bool others;
        lock (_lock)
        {
            others = _runs.Any(r => r != run && r.State == "running" && r.CatchPath != null
                && string.Equals(r.CatchPath, folder, ToolScanner.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        }

        if (others)
        {
            // This program has ended, so its files are complete and stop changing. Files another running program
            // is still writing keep changing: wait a moment and leave those.
            var (all, _) = CatchFolderMover.NewFiles(folder, run.CatchBefore!, run.TargetPath, false);
            if (all.Count > 0)
            {
                run.AppendText("\r\n\u001b[36m[Auffangordner: ein anderes Programm läuft noch – kurz warten, welche Dateien fertig sind …]\u001b[0m\r\n");
                run.Wake();
                var deadline = DateTime.UtcNow + CatchFolderMover.QuietTime + TimeSpan.FromSeconds(2);
                while (DateTime.UtcNow < deadline && all.Any(f => File.Exists(f) && DateTime.UtcNow - File.GetLastWriteTimeUtc(f) < CatchFolderMover.QuietTime))
                {
                    await Task.Delay(1000).ConfigureAwait(false);
                }
            }
        }

        var (files, left) = CatchFolderMover.NewFiles(folder, run.CatchBefore!, run.TargetPath, others);
        if (files.Count > 0)
        {
            run.AppendText("\r\n\u001b[36m[Auffangordner: " + Count(files.Count) + " in den Zielordner verschieben …]\u001b[0m\r\n");
            run.Wake();
        }

        var moved = 0;
        foreach (var f in files)
        {
            try
            {
                var rel = CatchFolderMover.MoveOne(f, folder, run.TargetPath);
                moved++;
                if (moved <= 50)
                {
                    run.AppendText("  " + rel + "\r\n");
                    run.Wake();
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Werkzeuge: could not move {File} into {Target}", f, run.TargetPath);
                run.AppendText("\u001b[31m  " + Path.GetFileName(f) + ": " + ex.Message + "\u001b[0m\r\n");
            }
        }

        CatchFolderMover.RemoveEmptyNewFolders(folder, run.CatchBefore!);
        if (moved > 0)
        {
            run.AppendText("\u001b[36m[" + Count(moved) + " in den Zielordner verschoben]\u001b[0m\r\n");
            _logger.LogInformation("Werkzeuge: moved {Count} files from {Folder} to {Target}", moved, folder, run.TargetPath);
        }

        if (left > 0)
        {
            run.AppendText("\u001b[33m[" + Count(left) + " im Auffangordner gelassen: noch unfertig oder von einem anderen laufenden Programm]\u001b[0m\r\n");
        }

        static string Count(int n) => n == 1 ? "1 Datei" : n + " Dateien";
    }

    /// <summary>Sends keyboard input to a run.</summary>
    /// <param name="run">Run.</param>
    /// <param name="data">Input as typed in the console.</param>
    public static void Write(Run run, string data)
    {
        var p = run.Process;
        if (p == null || run.State != "running" || string.IsNullOrEmpty(data))
        {
            return;
        }

        if (!p.IsPty)
        {
            // without a terminal, Enter must become a line break
            data = data.Replace("\r", ToolScanner.IsWindows ? "\r\n" : "\n", StringComparison.Ordinal);
        }

        p.Write(Encoding.UTF8.GetBytes(data));
    }

    /// <summary>Stops a run.</summary>
    /// <param name="run">Run.</param>
    public static void Stop(Run run)
    {
        if (run.State != "running" || run.Process == null)
        {
            return;
        }

        run.StopRequested = true;
        run.Process.Kill();
    }

    /// <summary>Removes a finished run from the list.</summary>
    /// <param name="id">Run id.</param>
    /// <returns>True when removed.</returns>
    public bool Remove(string id)
    {
        lock (_lock)
        {
            var r = _runs.FirstOrDefault(x => x.Id == id);
            if (r == null || r.State == "running")
            {
                return false;
            }

            _runs.Remove(r);
            return true;
        }
    }

    private void QueueLibraryScan(string targetPath)
    {
        if (Plugin.Instance?.Configuration.ScanLibraryAfterRun != true)
        {
            return;
        }

        try
        {
            var full = Path.GetFullPath(targetPath).TrimEnd('/', '\\');
            var inLibrary = _library.GetVirtualFolders()
                .SelectMany(f => f.Locations ?? Array.Empty<string>())
                .Select(l => Path.GetFullPath(l).TrimEnd('/', '\\'))
                .Any(l => IsSameOrInside(full, l) || IsSameOrInside(l, full));
            if (!inLibrary || Interlocked.Exchange(ref _scanQueued, 1) == 1)
            {
                return;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                    Interlocked.Exchange(ref _scanQueued, 0);
                    _logger.LogInformation("Werkzeuge: scanning the library after a run in {Path}", targetPath);
                    await _library.ValidateMediaLibrary(new Progress<double>(), CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Werkzeuge: library scan failed");
                }
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Werkzeuge: could not check the library folders");
        }
    }

    private static bool IsSameOrInside(string path, string folder)
    {
        var cmp = ToolScanner.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(path, folder, cmp) || path.StartsWith(folder + Path.DirectorySeparatorChar, cmp);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var r in List())
        {
            if (r.State == "running")
            {
                try
                {
                    r.StopRequested = true;
                    r.Process?.Kill();
                }
                catch (Exception)
                {
                    // shutting down
                }
            }
        }
    }
}
