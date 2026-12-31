using System;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Jellyfin.Plugin.FlimmerTools.Services;

/// <summary>libc calls for Linux and macOS (pseudo terminal, posix_spawn, signals).</summary>
internal static unsafe class UnixNative
{
    private static readonly object InitLock = new();
    private static bool _init;
    private static IntPtr _libc;

    public static bool IsMac => RuntimeInformation.IsOSPlatform(OSPlatform.OSX);

    public static int O_RDWR => 2;

    public static int O_NOCTTY => IsMac ? 0x20000 : 0x100;

    public static int O_CLOEXEC => IsMac ? 0x1000000 : 0x80000;

    public static nuint TIOCSWINSZ => IsMac ? 0x80087467u : 0x5414u;

    public static int POSIX_SPAWN_SETSIGDEF => 0x04;

    public static int POSIX_SPAWN_SETSIGMASK => 0x08;

    public static int POSIX_SPAWN_SETSID => IsMac ? 0x0400 : 0x80;

    public const int SIGHUP = 1;
    public const int SIGINT = 2;
    public const int SIGQUIT = 3;
    public const int SIGKILL = 9;
    public const int SIGUSR1 = 10;
    public const int SIGPIPE = 13;
    public const int SIGALRM = 14;
    public const int SIGTERM = 15;
    public const int EINTR = 4;
    public const int EIO = 5;

    public static int EAGAIN => IsMac ? 35 : 11;

    [StructLayout(LayoutKind.Sequential)]
    public struct WinSize
    {
        public ushort Row;
        public ushort Col;
        public ushort XPixel;
        public ushort YPixel;
    }

    /// <summary>Makes sure "libc" resolves to the real C library (libc.so.6, musl, libSystem).</summary>
    public static void Init()
    {
        lock (InitLock)
        {
            if (_init)
            {
                return;
            }

            _init = true;
            try
            {
                NativeLibrary.SetDllImportResolver(typeof(UnixNative).Assembly, Resolve);
            }
            catch (InvalidOperationException)
            {
                // already set
            }
        }
    }

    private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? path)
    {
        if (name != "libc")
        {
            return IntPtr.Zero;
        }

        if (_libc != IntPtr.Zero)
        {
            return _libc;
        }

        foreach (var candidate in new[] { "libc.so.6", "libc.musl-x86_64.so.1", "libc.musl-aarch64.so.1", "/usr/lib/libSystem.B.dylib", "libc.so", "libc" })
        {
            if (NativeLibrary.TryLoad(candidate, out var handle))
            {
                _libc = handle;
                return handle;
            }
        }

        return IntPtr.Zero;
    }

    public static bool CanExecute(string path)
    {
        Init();
        try
        {
            return access(path, 1) == 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static string Error(int errno) => Marshal.GetPInvokeErrorMessage(errno) + " (" + errno + ")";

    [DllImport("libc", SetLastError = true)]
    public static extern int access([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int mode);

    [DllImport("libc", SetLastError = true)]
    public static extern int posix_openpt(int flags);

    [DllImport("libc", SetLastError = true)]
    public static extern int grantpt(int fd);

    [DllImport("libc", SetLastError = true)]
    public static extern int unlockpt(int fd);

    [DllImport("libc", SetLastError = true)]
    public static extern IntPtr ptsname(int fd);

    [DllImport("libc", SetLastError = true, EntryPoint = "open")]
    public static extern int open_file([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, int mode);

    [DllImport("libc", SetLastError = true)]
    public static extern int close(int fd);

    [DllImport("libc", SetLastError = true)]
    public static extern int fcntl(int fd, int cmd, int arg);

    [DllImport("libc", SetLastError = true)]
    public static extern nint read(int fd, byte* buf, nint count);

    [DllImport("libc", SetLastError = true)]
    public static extern nint write(int fd, byte* buf, nint count);

    [DllImport("libc", SetLastError = true)]
    public static extern int ioctl(int fd, nuint request, ref WinSize size);

    [DllImport("libc", SetLastError = true)]
    public static extern int waitpid(int pid, out int status, int options);

    [DllImport("libc", SetLastError = true)]
    public static extern int kill(int pid, int sig);

    [DllImport("libc")]
    public static extern int posix_spawn_file_actions_init(IntPtr actions);

    [DllImport("libc")]
    public static extern int posix_spawn_file_actions_destroy(IntPtr actions);

    [DllImport("libc")]
    public static extern int posix_spawn_file_actions_addopen(IntPtr actions, int fd, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, int mode);

    [DllImport("libc")]
    public static extern int posix_spawn_file_actions_adddup2(IntPtr actions, int fd, int newFd);

    [DllImport("libc")]
    public static extern int posix_spawn_file_actions_addchdir_np(IntPtr actions, [MarshalAs(UnmanagedType.LPUTF8Str)] string path);

    [DllImport("libc")]
    public static extern int posix_spawnattr_init(IntPtr attr);

    [DllImport("libc")]
    public static extern int posix_spawnattr_destroy(IntPtr attr);

    [DllImport("libc")]
    public static extern int posix_spawnattr_setflags(IntPtr attr, short flags);

    [DllImport("libc")]
    public static extern int posix_spawnattr_setsigdefault(IntPtr attr, IntPtr set);

    [DllImport("libc")]
    public static extern int posix_spawnattr_setsigmask(IntPtr attr, IntPtr set);

    [DllImport("libc")]
    public static extern int sigemptyset(IntPtr set);

    [DllImport("libc")]
    public static extern int sigaddset(IntPtr set, int signal);

    [DllImport("libc")]
    public static extern int posix_spawn(out int pid, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, IntPtr actions, IntPtr attr, IntPtr[] argv, IntPtr[] envp);
}
