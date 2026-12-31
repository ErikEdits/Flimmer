using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.FlimmerTools.Services;

/// <summary>A program or script found in the tools folder.</summary>
public sealed class ToolInfo
{
    /// <summary>Gets the file name (also the id).</summary>
    public string Id { get; init; } = string.Empty;

    /// <summary>Gets the display name (file name without extension).</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Gets the kind shown in the dashboard, e.g. "Python-Skript".</summary>
    public string Kind { get; init; } = string.Empty;

    /// <summary>Gets the problem that keeps the tool from running, or null.</summary>
    public string? Problem { get; init; }

    /// <summary>Gets the full path of the file.</summary>
    public string Path { get; init; } = string.Empty;

    /// <summary>Gets the program that is started (the file itself or an interpreter).</summary>
    public string Exe { get; init; } = string.Empty;

    /// <summary>Gets the arguments placed before the user's arguments (e.g. the script path).</summary>
    public IReadOnlyList<string> PreArgs { get; init; } = Array.Empty<string>();

    /// <summary>Gets a value indicating whether this is a Windows batch file (needs cmd.exe quoting).</summary>
    public bool IsBatch { get; init; }

    /// <summary>Gets the file size in bytes.</summary>
    public long Size { get; init; }

    /// <summary>Gets the last change of the file.</summary>
    public DateTime Modified { get; init; }
}

/// <summary>Finds runnable programs and scripts in the tools folder.</summary>
public sealed class ToolScanner
{
    private static readonly HashSet<string> NotRunnable = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".json", ".xml", ".yml", ".yaml", ".ini", ".cfg", ".conf", ".toml", ".log", ".csv",
        ".dll", ".so", ".dylib", ".pdb", ".zip", ".7z", ".rar", ".gz", ".tar", ".xz", ".bz2", ".tgz",
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".ico", ".svg", ".mp4", ".mkv", ".mp3", ".flac", ".pdf",
        ".html", ".htm", ".css", ".map", ".pyc", ".lock", ".bak", ".tmp", ".part", ".db", ".sqlite"
    };

    private readonly ILogger<ToolScanner> _logger;

    /// <summary>Initializes a new instance of the <see cref="ToolScanner"/> class.</summary>
    /// <param name="logger">Logger.</param>
    public ToolScanner(ILogger<ToolScanner> logger)
    {
        _logger = logger;
    }

    /// <summary>Gets a value indicating whether the server runs on Windows.</summary>
    public static bool IsWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

    /// <summary>Gets the tools folder (created when missing).</summary>
    /// <returns>Absolute path.</returns>
    public static string Folder()
    {
        var plugin = Plugin.Instance;
        var configured = plugin?.Configuration.ToolsFolder?.Trim();
        var folder = string.IsNullOrEmpty(configured)
            ? System.IO.Path.Combine(plugin?.DataPath ?? AppContext.BaseDirectory, "flimmer-werkzeuge")
            : configured;
        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception)
        {
            // shown as "folder missing" in the dashboard
        }

        return folder;
    }

    /// <summary>Lists the tools in the tools folder.</summary>
    /// <returns>Tools, sorted by name.</returns>
    public IReadOnlyList<ToolInfo> Scan()
    {
        var folder = Folder();
        var list = new List<ToolInfo>();
        if (!Directory.Exists(folder))
        {
            return list;
        }

        foreach (var file in Directory.EnumerateFiles(folder))
        {
            var name = System.IO.Path.GetFileName(file);
            if (name.StartsWith('.') || NotRunnable.Contains(System.IO.Path.GetExtension(name)))
            {
                continue;
            }

            try
            {
                var tool = Describe(file);
                if (tool != null)
                {
                    list.Add(tool);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Werkzeuge: could not inspect {File}", file);
            }
        }

        return list.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Finds a tool by its id (file name). Only files the scan lists can be found.</summary>
    /// <param name="id">File name.</param>
    /// <returns>The tool or null.</returns>
    public ToolInfo? Find(string id) => Scan().FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.Ordinal));

    private static ToolInfo? Describe(string file)
    {
        var fi = new FileInfo(file);
        var name = fi.Name;
        var ext = fi.Extension.ToLowerInvariant();
        var head = ReadHead(file);
        var isElf = head.Length >= 4 && head[0] == 0x7F && head[1] == (byte)'E' && head[2] == (byte)'L' && head[3] == (byte)'F';
        var isMachO = head.Length >= 4 && (BitConverter.ToUInt32(head, 0) is 0xFEEDFACE or 0xFEEDFACF or 0xCEFAEDFE or 0xCFFAEDFE or 0xCAFEBABE or 0xBEBAFECA);
        var isPe = head.Length >= 2 && head[0] == (byte)'M' && head[1] == (byte)'Z';
        var shebang = ReadShebang(head);

        ToolInfo Make(string kind, string exe, IReadOnlyList<string> pre, string? problem = null, bool batch = false) => new()
        {
            Id = name,
            Name = System.IO.Path.GetFileNameWithoutExtension(name).Length > 0 ? System.IO.Path.GetFileNameWithoutExtension(name) : name,
            Kind = kind,
            Path = file,
            Exe = exe,
            PreArgs = pre,
            Problem = problem,
            IsBatch = batch,
            Size = fi.Length,
            Modified = fi.LastWriteTimeUtc
        };

        ToolInfo ByInterpreter(string kind, string[] names, IReadOnlyList<string> extra, string missing)
        {
            var exe = FindProgram(names);
            return exe == null
                ? Make(kind, string.Empty, Array.Empty<string>(), missing)
                : Make(kind, exe, extra.Concat(new[] { file }).ToArray());
        }

        if (IsWindows)
        {
            switch (ext)
            {
                case ".exe":
                case ".com":
                    return Make("Programm", file, Array.Empty<string>());
                case ".bat":
                case ".cmd":
                    return Make("Batch-Datei", Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe", Array.Empty<string>(), null, true);
                case ".ps1":
                    return ByInterpreter("PowerShell-Skript", new[] { "pwsh", "powershell" }, new[] { "-NoLogo", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File" }, "PowerShell fehlt auf dem Server.");
            }
        }
        else
        {
            if (isElf || isMachO)
            {
                var problem = EnsureExecutable(file) ? null : "Keine Ausführrechte – auf dem Server „chmod +x " + name + "“ ausführen.";
                return Make(ext == ".appimage" ? "AppImage" : "Programm", file, Array.Empty<string>(), problem);
            }

            if (shebang != null)
            {
                if (EnsureExecutable(file))
                {
                    return Make(KindFor(ext, shebang), file, Array.Empty<string>());
                }

                // not executable and chmod not allowed: start the interpreter from the #! line ourselves
                var parts = SplitShebang(shebang);
                if (parts.Count > 0)
                {
                    var interp = parts[0];
                    var rest = parts.Skip(1).ToList();
                    if (interp.EndsWith("/env", StringComparison.Ordinal) && rest.Count > 0)
                    {
                        if (rest[0] == "-S")
                        {
                            rest.RemoveAt(0);
                        }

                        var found = rest.Count > 0 ? FindProgram(new[] { rest[0] }) : null;
                        if (found == null)
                        {
                            return Make(KindFor(ext, shebang), string.Empty, Array.Empty<string>(), (rest.Count > 0 ? rest[0] : "Interpreter") + " fehlt auf dem Server.");
                        }

                        interp = found;
                        rest.RemoveAt(0);
                    }

                    if (File.Exists(interp))
                    {
                        return Make(KindFor(ext, shebang), interp, rest.Concat(new[] { file }).ToArray());
                    }

                    return Make(KindFor(ext, shebang), string.Empty, Array.Empty<string>(), interp + " fehlt auf dem Server.");
                }
            }

            switch (ext)
            {
                case ".exe":
                case ".com":
                    {
                        var wine = FindProgram(new[] { "wine", "wine64" });
                        return wine != null
                            ? Make("Windows-Programm (Wine)", wine, new[] { file })
                            : Make("Windows-Programm", string.Empty, Array.Empty<string>(), "Windows-Programm – läuft auf diesem Linux-Server nicht (Wine ist nicht installiert).");
                    }

                case ".bat":
                case ".cmd":
                    return Make("Batch-Datei", string.Empty, Array.Empty<string>(), "Windows-Batch-Datei – läuft auf Linux nicht. Als .sh-Skript schreiben.");
                case ".sh":
                    return ByInterpreter("Shell-Skript", new[] { "bash", "sh" }, Array.Empty<string>(), "bash/sh fehlt auf dem Server.");
                case ".ps1":
                    return ByInterpreter("PowerShell-Skript", new[] { "pwsh" }, new[] { "-NoLogo", "-NoProfile", "-File" }, "PowerShell (pwsh) ist auf dem Server nicht installiert.");
            }
        }

        // both systems
        switch (ext)
        {
            case ".py":
            case ".pyw":
                return IsWindows
                    ? ByInterpreter("Python-Skript", new[] { "python", "python3", "py" }, new[] { "-u" }, "Python ist auf dem Server nicht installiert.")
                    : ByInterpreter("Python-Skript", new[] { "python3", "python" }, new[] { "-u" }, "Python (python3) ist auf dem Server nicht installiert.");
            case ".js":
            case ".mjs":
            case ".cjs":
                return ByInterpreter("Node.js-Skript", new[] { "node" }, Array.Empty<string>(), "Node.js ist auf dem Server nicht installiert.");
            case ".jar":
                return ByInterpreter("Java-Programm", new[] { "java" }, new[] { "-jar" }, "Java ist auf dem Server nicht installiert.");
            case ".pl":
                return ByInterpreter("Perl-Skript", new[] { "perl" }, Array.Empty<string>(), "Perl ist auf dem Server nicht installiert.");
            case ".rb":
                return ByInterpreter("Ruby-Skript", new[] { "ruby" }, Array.Empty<string>(), "Ruby ist auf dem Server nicht installiert.");
            case ".php":
                return ByInterpreter("PHP-Skript", new[] { "php" }, Array.Empty<string>(), "PHP ist auf dem Server nicht installiert.");
            case ".sh":
                {
                    var bash = FindProgram(new[] { "bash", "sh" });
                    return bash != null
                        ? Make("Shell-Skript", bash, new[] { file })
                        : Make("Shell-Skript", string.Empty, Array.Empty<string>(), "Für .sh-Skripte braucht der Windows-Server bash (z. B. Git Bash).");
                }
        }

        if (IsWindows && (isElf || (shebang != null && ext.Length == 0)))
        {
            return Make("Linux-Programm", string.Empty, Array.Empty<string>(), "Linux-Programm – läuft auf diesem Windows-Server nicht.");
        }

        if (!IsWindows && isPe)
        {
            var wine = FindProgram(new[] { "wine", "wine64" });
            return wine != null
                ? Make("Windows-Programm (Wine)", wine, new[] { file })
                : Make("Windows-Programm", string.Empty, Array.Empty<string>(), "Windows-Programm – läuft auf diesem Linux-Server nicht (Wine ist nicht installiert).");
        }

        return null;
    }

    private static string KindFor(string ext, string shebang)
    {
        var s = shebang.ToLowerInvariant();
        if (ext == ".py" || s.Contains("python", StringComparison.Ordinal))
        {
            return "Python-Skript";
        }

        if (ext == ".js" || s.Contains("node", StringComparison.Ordinal))
        {
            return "Node.js-Skript";
        }

        if (s.Contains("pwsh", StringComparison.Ordinal))
        {
            return "PowerShell-Skript";
        }

        if (s.Contains("perl", StringComparison.Ordinal))
        {
            return "Perl-Skript";
        }

        if (s.Contains("ruby", StringComparison.Ordinal))
        {
            return "Ruby-Skript";
        }

        return "Shell-Skript";
    }

    private static byte[] ReadHead(string file)
    {
        try
        {
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buf = new byte[256];
            var n = fs.Read(buf, 0, buf.Length);
            return buf.AsSpan(0, n).ToArray();
        }
        catch (Exception)
        {
            return Array.Empty<byte>();
        }
    }

    private static string? ReadShebang(byte[] head)
    {
        var start = head.Length >= 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF ? 3 : 0;
        if (head.Length < start + 2 || head[start] != (byte)'#' || head[start + 1] != (byte)'!')
        {
            return null;
        }

        var end = Array.IndexOf(head, (byte)'\n', start);
        var line = Encoding.UTF8.GetString(head, start + 2, (end < 0 ? head.Length : end) - start - 2).Trim('\r', ' ', '\t');
        return line.Length > 0 ? line : null;
    }

    private static List<string> SplitShebang(string line) =>
        line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).ToList();

    /// <summary>Makes a file executable (Linux/macOS). Returns whether this process may run it.</summary>
    /// <param name="file">File.</param>
    /// <returns>True when runnable.</returns>
    private static bool EnsureExecutable(string file)
    {
        if (OperatingSystem.IsWindows())
        {
            return true;
        }

        if (UnixNative.CanExecute(file))
        {
            return true;
        }

        try
        {
            var mode = File.GetUnixFileMode(file);
            File.SetUnixFileMode(file, mode | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        }
        catch (Exception)
        {
            return false;
        }

        return UnixNative.CanExecute(file);
    }

    /// <summary>Finds a program in PATH (and the usual folders on Linux).</summary>
    /// <param name="names">Names to try, in order.</param>
    /// <returns>Full path or null.</returns>
    public static string? FindProgram(IEnumerable<string> names)
    {
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(d => d.Trim('"'))
            .ToList();
        if (!IsWindows)
        {
            foreach (var d in new[] { "/usr/local/sbin", "/usr/local/bin", "/usr/sbin", "/usr/bin", "/sbin", "/bin", "/opt/homebrew/bin" })
            {
                if (!dirs.Contains(d))
                {
                    dirs.Add(d);
                }
            }
        }
        else
        {
            var sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
            foreach (var d in new[] { sys, System.IO.Path.Combine(sys, "WindowsPowerShell", "v1.0") })
            {
                if (!string.IsNullOrEmpty(d) && !dirs.Contains(d, StringComparer.OrdinalIgnoreCase))
                {
                    dirs.Add(d);
                }
            }
        }

        var exts = IsWindows ? new[] { ".exe", ".cmd", ".bat", string.Empty } : new[] { string.Empty };
        foreach (var name in names)
        {
            foreach (var dir in dirs)
            {
                foreach (var ext in exts)
                {
                    try
                    {
                        var p = System.IO.Path.Combine(dir, name + ext);
                        if (File.Exists(p) && (IsWindows || UnixNative.CanExecute(p)))
                        {
                            // the Microsoft Store "python.exe" stub only opens the Store
                            if (IsWindows && p.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase) && new FileInfo(p).Length == 0)
                            {
                                continue;
                            }

                            return p;
                        }
                    }
                    catch (Exception)
                    {
                        // bad PATH entry
                    }
                }
            }
        }

        return null;
    }
}

/// <summary>Splits the user's input into arguments and builds Windows command lines.</summary>
public static class Args
{
    /// <summary>Splits like a shell: spaces separate, "…" and '…' group, \" is a quote.</summary>
    /// <param name="input">Input text.</param>
    /// <returns>Arguments.</returns>
    public static List<string> Split(string? input)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(input))
        {
            return result;
        }

        var sb = new StringBuilder();
        var has = false;
        char quote = '\0';
        for (var i = 0; i < input.Length; i++)
        {
            var c = input[i];
            if (c == '\\' && i + 1 < input.Length && (input[i + 1] == '"' || input[i + 1] == '\''))
            {
                sb.Append(input[++i]);
                has = true;
                continue;
            }

            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }
                else
                {
                    sb.Append(c);
                }

                continue;
            }

            if (c == '"' || c == '\'')
            {
                quote = c;
                has = true;
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                if (has)
                {
                    result.Add(sb.ToString());
                    sb.Clear();
                    has = false;
                }

                continue;
            }

            sb.Append(c);
            has = true;
        }

        if (has)
        {
            result.Add(sb.ToString());
        }

        return result;
    }

    /// <summary>Builds a Windows command line (CommandLineToArgvW rules).</summary>
    /// <param name="args">Arguments, the first is the program.</param>
    /// <param name="forCmd">Quote everything cmd.exe would interpret.</param>
    /// <returns>Command line.</returns>
    public static string WindowsCommandLine(IEnumerable<string> args, bool forCmd = false)
    {
        var sb = new StringBuilder();
        foreach (var arg in args)
        {
            if (sb.Length > 0)
            {
                sb.Append(' ');
            }

            var needs = arg.Length == 0 || arg.Any(c => char.IsWhiteSpace(c) || c == '"' || (forCmd && "&|<>^(),;=!%".Contains(c, StringComparison.Ordinal)));
            if (!needs)
            {
                sb.Append(arg);
                continue;
            }

            sb.Append('"');
            var idx = 0;
            while (idx < arg.Length)
            {
                var c = arg[idx++];
                if (c == '\\')
                {
                    var n = 1;
                    while (idx < arg.Length && arg[idx] == '\\')
                    {
                        idx++;
                        n++;
                    }

                    if (idx == arg.Length)
                    {
                        sb.Append('\\', n * 2);
                    }
                    else if (arg[idx] == '"')
                    {
                        sb.Append('\\', (n * 2) + 1).Append('"');
                        idx++;
                    }
                    else
                    {
                        sb.Append('\\', n);
                    }

                    continue;
                }

                if (c == '"')
                {
                    sb.Append(forCmd ? "\"\"" : "\\\"");
                    continue;
                }

                sb.Append(c);
            }

            sb.Append('"');
        }

        return sb.ToString();
    }
}
