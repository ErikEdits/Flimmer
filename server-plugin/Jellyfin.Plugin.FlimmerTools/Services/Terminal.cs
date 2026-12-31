using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;

namespace Jellyfin.Plugin.FlimmerTools.Services;

/// <summary>What to start.</summary>
internal sealed class TerminalStart
{
    public string Exe { get; init; } = string.Empty;

    public IReadOnlyList<string> Args { get; init; } = Array.Empty<string>();

    public string Cwd { get; init; } = string.Empty;

    public IDictionary<string, string> Env { get; init; } = new Dictionary<string, string>();

    public int Cols { get; init; } = 120;

    public int Rows { get; init; } = 32;

    /// <summary>Gets a value indicating whether Exe is cmd.exe and Args[0] the batch file.</summary>
    public bool IsBatch { get; init; }

    public Dictionary<string, string> FullEnvironment()
    {
        var cmp = ToolScanner.IsWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var env = new Dictionary<string, string>(cmp);
        foreach (DictionaryEntry e in Environment.GetEnvironmentVariables())
        {
            if (e.Key is string k && e.Value is string v)
            {
                env[k] = v;
            }
        }

        foreach (var kv in Env)
        {
            env[kv.Key] = kv.Value;
        }

        return env;
    }

    /// <summary>Windows command line for CreateProcess.</summary>
    public string WindowsCommandLine()
    {
        if (IsBatch)
        {
            return Services.Args.WindowsCommandLine(new[] { Exe }) + " /d /s /c \"" + Services.Args.WindowsCommandLine(Args, true) + "\"";
        }

        return Services.Args.WindowsCommandLine(new[] { Exe }.Concat(Args));
    }
}

/// <summary>A started program with its console.</summary>
internal interface ITerminalProcess : IDisposable
{
    int Pid { get; }

    /// <summary>Gets how the console works: "ConPTY", "PTY" or "Pipes".</summary>
    string Mode { get; }

    bool IsPty { get; }

    /// <summary>Gets a task that ends with the exit code once the program has ended and its output is read.</summary>
    Task<int> Completion { get; }

    void Write(byte[] data);

    void Resize(int cols, int rows);

    void Kill();
}

/// <summary>Starts a program in the best console the server offers.</summary>
internal static class TerminalFactory
{
    public static ITerminalProcess Start(TerminalStart start, Action<byte[], int> onOutput, ILogger logger)
    {
        try
        {
            if (ToolScanner.IsWindows)
            {
                if (WindowsConPty.Supported())
                {
                    return WindowsConPty.Start(start, onOutput);
                }
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux) || RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                return UnixPty.Start(start, onOutput);
            }
        }
        catch (Exception ex) when (ex is not FileNotFoundException)
        {
            logger.LogWarning(ex, "Werkzeuge: no terminal for {Exe}, falling back to plain pipes", start.Exe);
        }

        return PipeTerminal.Start(start, onOutput);
    }
}

/// <summary>Windows pseudo console (Windows 10 1809 and newer).</summary>
internal sealed class WindowsConPty : ITerminalProcess
{
    private const uint EXTENDED_STARTUPINFO_PRESENT = 0x00080000;
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    private const int STARTF_USESTDHANDLES = 0x00000100;
    private static readonly IntPtr ProcThreadAttributePseudoConsole = (IntPtr)0x00020016;

    private readonly object _writeLock = new();
    private readonly TaskCompletionSource<int> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private IntPtr _hpc;
    private IntPtr _hProcess;
    private FileStream? _input;
    private FileStream? _output;
    private int _closed;

    private WindowsConPty()
    {
    }

    public int Pid { get; private set; }

    public string Mode => "ConPTY";

    public bool IsPty => true;

    public Task<int> Completion => _done.Task;

    public static bool Supported()
    {
        var k = NativeLibrary.Load("kernel32.dll");
        return NativeLibrary.TryGetExport(k, "CreatePseudoConsole", out _);
    }

    public static WindowsConPty Start(TerminalStart s, Action<byte[], int> onOutput)
    {
        var t = new WindowsConPty();
        if (!CreatePipe(out var inRead, out var inWrite, IntPtr.Zero, 0) || !CreatePipe(out var outRead, out var outWrite, IntPtr.Zero, 0))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        var hr = CreatePseudoConsole(new Coord { X = (short)s.Cols, Y = (short)s.Rows }, inRead, outWrite, 0, out t._hpc);
        inRead.Dispose();
        outWrite.Dispose();
        if (hr != 0)
        {
            inWrite.Dispose();
            outRead.Dispose();
            throw new Win32Exception(hr);
        }

        var size = IntPtr.Zero;
        InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
        var list = Marshal.AllocHGlobal(size);
        var envBlock = IntPtr.Zero;
        try
        {
            if (!InitializeProcThreadAttributeList(list, 1, 0, ref size)
                || !UpdateProcThreadAttribute(list, 0, ProcThreadAttributePseudoConsole, t._hpc, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            var si = new StartupInfoEx();
            si.StartupInfo.cb = Marshal.SizeOf<StartupInfoEx>();
            si.StartupInfo.dwFlags = STARTF_USESTDHANDLES; // stdio comes from the pseudo console, not from Jellyfin's redirected handles
            si.lpAttributeList = list;

            var env = new StringBuilder();
            foreach (var kv in s.FullEnvironment().OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                env.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
            }

            env.Append('\0');
            envBlock = Marshal.StringToHGlobalUni(env.ToString());
            var cmd = new StringBuilder(s.WindowsCommandLine());
            if (!CreateProcessW(null, cmd, IntPtr.Zero, IntPtr.Zero, false, EXTENDED_STARTUPINFO_PRESENT | CREATE_UNICODE_ENVIRONMENT, envBlock, s.Cwd, ref si, out var pi))
            {
                var err = Marshal.GetLastWin32Error();
                ClosePseudoConsole(t._hpc);
                inWrite.Dispose();
                outRead.Dispose();
                throw new Win32Exception(err);
            }

            CloseHandle(pi.hThread);
            t._hProcess = pi.hProcess;
            t.Pid = pi.dwProcessId;
        }
        finally
        {
            DeleteProcThreadAttributeList(list);
            Marshal.FreeHGlobal(list);
            if (envBlock != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(envBlock);
            }
        }

        t._input = new FileStream(inWrite, FileAccess.Write, 1, false);
        t._output = new FileStream(outRead, FileAccess.Read, 1, false);
        var reader = new Thread(() =>
        {
            var buf = new byte[16384];
            try
            {
                int n;
                while ((n = t._output.Read(buf, 0, buf.Length)) > 0)
                {
                    onOutput(buf, n);
                }
            }
            catch (Exception)
            {
                // pipe closed
            }
        })
        { IsBackground = true, Name = "werkzeuge-conpty-read" };
        reader.Start();

        var waiter = new Thread(() =>
        {
            WaitForSingleObject(t._hProcess, uint.MaxValue);
            GetExitCodeProcess(t._hProcess, out var code);
            Thread.Sleep(300); // let the console send the last lines
            t.ClosePty();
            reader.Join(3000);
            t._done.TrySetResult(unchecked((int)code));
        })
        { IsBackground = true, Name = "werkzeuge-conpty-wait" };
        waiter.Start();
        return t;
    }

    public void Write(byte[] data)
    {
        lock (_writeLock)
        {
            try
            {
                _input?.Write(data, 0, data.Length);
                _input?.Flush();
            }
            catch (Exception)
            {
                // program already gone
            }
        }
    }

    public void Resize(int cols, int rows)
    {
        if (_hpc != IntPtr.Zero && Volatile.Read(ref _closed) == 0)
        {
            ResizePseudoConsole(_hpc, new Coord { X = (short)Math.Clamp(cols, 20, 500), Y = (short)Math.Clamp(rows, 5, 200) });
        }
    }

    public void Kill()
    {
        try
        {
            using var p = Process.GetProcessById(Pid);
            p.Kill(true);
        }
        catch (Exception)
        {
            if (_hProcess != IntPtr.Zero)
            {
                TerminateProcess(_hProcess, 1);
            }
        }
    }

    public void Dispose()
    {
        ClosePty();
        _input?.Dispose();
        _output?.Dispose();
        if (_hProcess != IntPtr.Zero)
        {
            CloseHandle(_hProcess);
            _hProcess = IntPtr.Zero;
        }
    }

    private void ClosePty()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 0 && _hpc != IntPtr.Zero)
        {
            ClosePseudoConsole(_hpc);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Coord
    {
        public short X;
        public short Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int cb;
        public IntPtr lpReserved;
        public IntPtr lpDesktop;
        public IntPtr lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public StartupInfo StartupInfo;
        public IntPtr lpAttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CreatePipe(out SafeFileHandle hReadPipe, out SafeFileHandle hWritePipe, IntPtr lpPipeAttributes, int nSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int CreatePseudoConsole(Coord size, SafeFileHandle hInput, SafeFileHandle hOutput, uint dwFlags, out IntPtr phPC);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int ResizePseudoConsole(IntPtr hPC, Coord size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern void ClosePseudoConsole(IntPtr hPC);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr lpAttributeList, int dwAttributeCount, int dwFlags, ref IntPtr lpSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(IntPtr lpAttributeList, uint dwFlags, IntPtr attribute, IntPtr lpValue, IntPtr cbSize, IntPtr lpPreviousValue, IntPtr lpReturnSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern void DeleteProcThreadAttributeList(IntPtr lpAttributeList);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessW(string? lpApplicationName, StringBuilder lpCommandLine, IntPtr lpProcessAttributes, IntPtr lpThreadAttributes, bool bInheritHandles, uint dwCreationFlags, IntPtr lpEnvironment, string? lpCurrentDirectory, ref StartupInfoEx lpStartupInfo, out ProcessInformation lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}

/// <summary>Pseudo terminal on Linux and macOS (posix_openpt + posix_spawn, no fork in managed code).</summary>
internal sealed class UnixPty : ITerminalProcess
{
    private readonly object _writeLock = new();
    private readonly TaskCompletionSource<int> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _master = -1;
    private int _slave = -1;
    private int _exited;

    private UnixPty()
    {
    }

    public int Pid { get; private set; }

    public string Mode => "PTY";

    public bool IsPty => true;

    public Task<int> Completion => _done.Task;

    public static unsafe UnixPty Start(TerminalStart s, Action<byte[], int> onOutput)
    {
        UnixNative.Init();
        var t = new UnixPty();
        var master = UnixNative.posix_openpt(UnixNative.O_RDWR | UnixNative.O_NOCTTY | UnixNative.O_CLOEXEC);
        if (master < 0)
        {
            master = UnixNative.posix_openpt(UnixNative.O_RDWR | UnixNative.O_NOCTTY);
            if (master < 0)
            {
                throw new IOException("posix_openpt: " + UnixNative.Error(Marshal.GetLastPInvokeError()));
            }

            UnixNative.fcntl(master, 2, 1); // F_SETFD, FD_CLOEXEC
        }

        t._master = master;
        if (UnixNative.grantpt(master) != 0 || UnixNative.unlockpt(master) != 0)
        {
            var err = Marshal.GetLastPInvokeError();
            UnixNative.close(master);
            throw new IOException("grantpt/unlockpt: " + UnixNative.Error(err));
        }

        string ptsPath;
        lock (typeof(UnixPty))
        {
            ptsPath = Marshal.PtrToStringUTF8(UnixNative.ptsname(master)) ?? string.Empty;
        }

        if (ptsPath.Length == 0)
        {
            UnixNative.close(master);
            throw new IOException("ptsname failed");
        }

        // The parent keeps the slave side open until the program has ended, so reading never stops early.
        t._slave = UnixNative.open_file(ptsPath, UnixNative.O_RDWR | UnixNative.O_NOCTTY | UnixNative.O_CLOEXEC, 0);
        var ws = new UnixNative.WinSize { Col = (ushort)s.Cols, Row = (ushort)s.Rows };
        UnixNative.ioctl(master, UnixNative.TIOCSWINSZ, ref ws);

        var exe = s.Exe;
        var argv = new List<string> { s.Exe };
        argv.AddRange(s.Args);

        var actions = Marshal.AllocHGlobal(1024);
        var attr = Marshal.AllocHGlobal(1024);
        var sigDefault = Marshal.AllocHGlobal(256);
        var sigMask = Marshal.AllocHGlobal(256);
        new Span<byte>((void*)actions, 1024).Clear();
        new Span<byte>((void*)attr, 1024).Clear();
        new Span<byte>((void*)sigDefault, 256).Clear();
        new Span<byte>((void*)sigMask, 256).Clear();
        var strings = new List<IntPtr>();
        try
        {
            UnixNative.posix_spawn_file_actions_init(actions);
            var chdirOk = false;
            try
            {
                chdirOk = UnixNative.posix_spawn_file_actions_addchdir_np(actions, s.Cwd) == 0;
            }
            catch (EntryPointNotFoundException)
            {
                chdirOk = false;
            }

            if (!chdirOk)
            {
                // old C library: change the folder through /bin/sh
                // sh -c SCRIPT CWD EXE ARGS...: $0 = folder, "$@" = program and its arguments
                argv.InsertRange(0, new[] { "/bin/sh", "-c", "cd \"$0\" && exec \"$@\"", s.Cwd });
                exe = "/bin/sh";
            }

            UnixNative.posix_spawn_file_actions_addopen(actions, 0, ptsPath, UnixNative.O_RDWR, 0);
            UnixNative.posix_spawn_file_actions_adddup2(actions, 0, 1);
            UnixNative.posix_spawn_file_actions_adddup2(actions, 0, 2);

            UnixNative.posix_spawnattr_init(attr);
            UnixNative.sigemptyset(sigDefault);
            foreach (var sig in new[] { UnixNative.SIGHUP, UnixNative.SIGINT, UnixNative.SIGQUIT, UnixNative.SIGPIPE, UnixNative.SIGALRM, UnixNative.SIGTERM })
            {
                UnixNative.sigaddset(sigDefault, sig);
            }

            UnixNative.sigemptyset(sigMask);
            UnixNative.posix_spawnattr_setsigdefault(attr, sigDefault);
            UnixNative.posix_spawnattr_setsigmask(attr, sigMask);
            UnixNative.posix_spawnattr_setflags(attr, (short)(UnixNative.POSIX_SPAWN_SETSID | UnixNative.POSIX_SPAWN_SETSIGDEF | UnixNative.POSIX_SPAWN_SETSIGMASK));

            var argvPtrs = new IntPtr[argv.Count + 1];
            for (var i = 0; i < argv.Count; i++)
            {
                argvPtrs[i] = Marshal.StringToCoTaskMemUTF8(argv[i]);
                strings.Add(argvPtrs[i]);
            }

            var env = s.FullEnvironment().Select(kv => kv.Key + "=" + kv.Value).ToList();
            var envPtrs = new IntPtr[env.Count + 1];
            for (var i = 0; i < env.Count; i++)
            {
                envPtrs[i] = Marshal.StringToCoTaskMemUTF8(env[i]);
                strings.Add(envPtrs[i]);
            }

            var rc = UnixNative.posix_spawn(out var pid, exe, actions, attr, argvPtrs, envPtrs);
            if (rc != 0)
            {
                UnixNative.close(master);
                if (t._slave >= 0)
                {
                    UnixNative.close(t._slave);
                }

                throw new IOException("posix_spawn " + exe + ": " + UnixNative.Error(rc));
            }

            t.Pid = pid;
        }
        finally
        {
            UnixNative.posix_spawn_file_actions_destroy(actions);
            UnixNative.posix_spawnattr_destroy(attr);
            Marshal.FreeHGlobal(actions);
            Marshal.FreeHGlobal(attr);
            Marshal.FreeHGlobal(sigDefault);
            Marshal.FreeHGlobal(sigMask);
            foreach (var p in strings)
            {
                Marshal.FreeCoTaskMem(p);
            }
        }

        var reader = new Thread(() =>
        {
            var buf = new byte[16384];
            fixed (byte* p = buf)
            {
                while (true)
                {
                    var n = UnixNative.read(t._master, p, buf.Length);
                    if (n > 0)
                    {
                        onOutput(buf, (int)n);
                        continue;
                    }

                    if (n < 0 && Marshal.GetLastPInvokeError() == UnixNative.EINTR)
                    {
                        continue;
                    }

                    break; // EOF or EIO: nobody holds the terminal any more
                }
            }
        })
        { IsBackground = true, Name = "werkzeuge-pty-read" };
        reader.Start();

        var waiter = new Thread(() =>
        {
            int status = 0;
            int r;
            do
            {
                r = UnixNative.waitpid(t.Pid, out status, 0);
            }
            while (r < 0 && Marshal.GetLastPInvokeError() == UnixNative.EINTR);

            var code = r < 0 ? -1 : (status & 0x7F) == 0 ? (status >> 8) & 0xFF : 128 + (status & 0x7F);
            Volatile.Write(ref t._exited, 1);
            Thread.Sleep(100);
            var slave = Interlocked.Exchange(ref t._slave, -1);
            if (slave >= 0)
            {
                UnixNative.close(slave);
            }

            reader.Join(2000); // background children may still hold the terminal; do not wait for them forever
            t._done.TrySetResult(code);
        })
        { IsBackground = true, Name = "werkzeuge-pty-wait" };
        waiter.Start();
        return t;
    }

    public unsafe void Write(byte[] data)
    {
        lock (_writeLock)
        {
            fixed (byte* p = data)
            {
                var off = 0;
                var tries = 0;
                while (off < data.Length && _master >= 0)
                {
                    var n = UnixNative.write(_master, p + off, data.Length - off);
                    if (n > 0)
                    {
                        off += (int)n;
                        continue;
                    }

                    var err = Marshal.GetLastPInvokeError();
                    if (n < 0 && (err == UnixNative.EINTR || err == UnixNative.EAGAIN) && tries++ < 50)
                    {
                        Thread.Sleep(10);
                        continue;
                    }

                    break;
                }
            }
        }
    }

    public void Resize(int cols, int rows)
    {
        if (_master >= 0)
        {
            var ws = new UnixNative.WinSize { Col = (ushort)Math.Clamp(cols, 20, 500), Row = (ushort)Math.Clamp(rows, 5, 200) };
            UnixNative.ioctl(_master, UnixNative.TIOCSWINSZ, ref ws);
        }
    }

    public void Kill()
    {
        if (Pid <= 0 || Volatile.Read(ref _exited) == 1)
        {
            return;
        }

        UnixNative.kill(-Pid, UnixNative.SIGTERM);
        UnixNative.kill(Pid, UnixNative.SIGTERM);
        _ = Task.Run(async () =>
        {
            await Task.Delay(3000).ConfigureAwait(false);
            if (Volatile.Read(ref _exited) == 0)
            {
                UnixNative.kill(-Pid, UnixNative.SIGKILL);
                UnixNative.kill(Pid, UnixNative.SIGKILL);
            }
        });
    }

    public void Dispose()
    {
        var slave = Interlocked.Exchange(ref _slave, -1);
        if (slave >= 0)
        {
            UnixNative.close(slave);
        }

        if (_done.Task.IsCompleted)
        {
            var m = Interlocked.Exchange(ref _master, -1);
            if (m >= 0)
            {
                UnixNative.close(m);
            }
        }
    }
}

/// <summary>Fallback without a terminal: plain stdin/stdout/stderr pipes.</summary>
internal sealed class PipeTerminal : ITerminalProcess
{
    private readonly TaskCompletionSource<int> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _writeLock = new();
    private Process? _process;

    public int Pid { get; private set; }

    public string Mode => "Pipes";

    public bool IsPty => false;

    public Task<int> Completion => _done.Task;

    public static PipeTerminal Start(TerminalStart s, Action<byte[], int> onOutput)
    {
        var psi = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = s.Cwd
        };
        if (s.IsBatch)
        {
            psi.FileName = s.Exe;
            psi.Arguments = "/d /s /c \"" + Args.WindowsCommandLine(s.Args, true) + "\"";
        }
        else
        {
            psi.FileName = s.Exe;
            foreach (var a in s.Args)
            {
                psi.ArgumentList.Add(a);
            }
        }

        foreach (var kv in s.Env)
        {
            psi.Environment[kv.Key] = kv.Value;
        }

        var t = new PipeTerminal();
        var p = Process.Start(psi) ?? throw new IOException("could not start " + s.Exe);
        t._process = p;
        t.Pid = p.Id;
        var outLock = new object();
        Thread Pump(Stream stream, string name)
        {
            var th = new Thread(() =>
            {
                var buf = new byte[16384];
                try
                {
                    int n;
                    while ((n = stream.Read(buf, 0, buf.Length)) > 0)
                    {
                        lock (outLock)
                        {
                            onOutput(buf, n);
                        }
                    }
                }
                catch (Exception)
                {
                    // closed
                }
            })
            { IsBackground = true, Name = name };
            th.Start();
            return th;
        }

        var a1 = Pump(p.StandardOutput.BaseStream, "werkzeuge-out");
        var a2 = Pump(p.StandardError.BaseStream, "werkzeuge-err");
        _ = Task.Run(async () =>
        {
            await p.WaitForExitAsync().ConfigureAwait(false);
            a1.Join(2000);
            a2.Join(2000);
            t._done.TrySetResult(p.ExitCode);
        });
        return t;
    }

    public void Write(byte[] data)
    {
        lock (_writeLock)
        {
            try
            {
                var s = _process?.StandardInput.BaseStream;
                if (s != null)
                {
                    s.Write(data, 0, data.Length);
                    s.Flush();
                }
            }
            catch (Exception)
            {
                // program already gone
            }
        }
    }

    public void Resize(int cols, int rows)
    {
        // no terminal, nothing to resize
    }

    public void Kill()
    {
        try
        {
            _process?.Kill(true);
        }
        catch (Exception)
        {
            // already gone
        }
    }

    public void Dispose()
    {
        _process?.Dispose();
    }
}
