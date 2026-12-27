using System.Runtime.InteropServices;
using System.Text;

namespace Flimmer.Player;

/// <summary>Minimal libmpv (client API) wrapper.</summary>
public sealed class Mpv : IDisposable
{
    private const string Lib = "libmpv-2.dll";

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr mpv_create();
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int mpv_initialize(IntPtr ctx);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern void mpv_terminate_destroy(IntPtr ctx);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int mpv_set_option_string(IntPtr ctx, byte[] name, byte[] data);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int mpv_set_property_string(IntPtr ctx, byte[] name, byte[] data);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr mpv_get_property_string(IntPtr ctx, byte[] name);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int mpv_command(IntPtr ctx, IntPtr[] args);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int mpv_command_async(IntPtr ctx, ulong replyUserdata, IntPtr[] args);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int mpv_observe_property(IntPtr ctx, ulong replyUserdata, byte[] name, int format);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr mpv_wait_event(IntPtr ctx, double timeout);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern void mpv_wakeup(IntPtr ctx);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern void mpv_free(IntPtr data);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr mpv_error_string(int error);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern int mpv_request_log_messages(IntPtr ctx, byte[] minLevel);

    private enum Format { None = 0, String = 1, OsdString = 2, Flag = 3, Int64 = 4, Double = 5, Node = 6 }

    public enum EventId
    {
        None = 0, Shutdown = 1, LogMessage = 2, GetPropertyReply = 3, SetPropertyReply = 4, CommandReply = 5,
        StartFile = 6, EndFile = 7, FileLoaded = 8, Idle = 11, Tick = 14, ClientMessage = 16, VideoReconfig = 17,
        AudioReconfig = 18, Seek = 20, PlaybackRestart = 21, PropertyChange = 22, QueueOverflow = 24, Hook = 25,
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MpvEvent
    {
        public EventId event_id;
        public int error;
        public ulong reply_userdata;
        public IntPtr data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MpvEventProperty
    {
        public IntPtr name;
        public Format format;
        public IntPtr data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MpvEventEndFile
    {
        public int reason; // 0 eof, 2 stop, 3 quit, 4 error, 5 redirect
        public int error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MpvEventLogMessage
    {
        public IntPtr prefix;
        public IntPtr level;
        public IntPtr text;
        public int log_level;
    }

    private IntPtr _ctx;
    private Thread? _eventThread;
    private volatile bool _disposed;

    /// <summary>Raised on the mpv event thread: property name and value (double, bool, long, string or null).</summary>
    public event Action<string, object?>? PropertyChanged;
    public event Action<EventId, int>? Event; // id, end-file reason (or 0)

    /// <summary>Raised on the mpv event thread for mpv's own messages: module, level, text.</summary>
    public event Action<string, string, string>? LogMessage;

    /// <summary>Asks mpv for its messages from this level up (fatal, error, warn, info, v).</summary>
    public void RequestLogMessages(string minLevel) => mpv_request_log_messages(_ctx, U8(minLevel));

    public Mpv()
    {
        _ctx = mpv_create();
        if (_ctx == IntPtr.Zero) throw new InvalidOperationException("mpv_create failed");
    }

    public static bool IsAvailable()
    {
        try { return NativeLibrary.TryLoad(Lib, typeof(Mpv).Assembly, null, out _); }
        catch { return false; }
    }

    private static byte[] U8(string s) => Encoding.UTF8.GetBytes(s + "\0");

    public void SetOption(string name, string value)
    {
        var r = mpv_set_option_string(_ctx, U8(name), U8(value));
        if (r < 0) Core.Log.Warn($"mpv option {name}={value}: {ErrorString(r)}");
    }

    public void Initialize()
    {
        var r = mpv_initialize(_ctx);
        if (r < 0) throw new InvalidOperationException("mpv_initialize: " + ErrorString(r));
        _eventThread = new Thread(EventLoop) { IsBackground = true, Name = "mpv-events" };
        _eventThread.Start();
    }

    public void Set(string name, string value)
    {
        if (_disposed) return;
        var r = mpv_set_property_string(_ctx, U8(name), U8(value));
        if (r < 0) Core.Log.Warn($"mpv set {name}={value}: {ErrorString(r)}");
    }

    public void Set(string name, double value) => Set(name, value.ToString(System.Globalization.CultureInfo.InvariantCulture));
    public void Set(string name, bool value) => Set(name, value ? "yes" : "no");

    public string? Get(string name)
    {
        if (_disposed) return null;
        var p = mpv_get_property_string(_ctx, U8(name));
        if (p == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUTF8(p); }
        finally { mpv_free(p); }
    }

    public double GetDouble(string name, double fallback = 0) =>
        double.TryParse(Get(name), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : fallback;

    public void Command(params string[] args) => RunCommand(args, async: false);
    public void CommandAsync(params string[] args) => RunCommand(args, async: true);

    private void RunCommand(string[] args, bool async)
    {
        if (_disposed) return;
        var ptrs = new IntPtr[args.Length + 1];
        try
        {
            for (var i = 0; i < args.Length; i++)
            {
                var b = U8(args[i]);
                ptrs[i] = Marshal.AllocHGlobal(b.Length);
                Marshal.Copy(b, 0, ptrs[i], b.Length);
            }
            var r = async ? mpv_command_async(_ctx, 0, ptrs) : mpv_command(_ctx, ptrs);
            if (r < 0) Core.Log.Warn($"mpv command {string.Join(' ', args)}: {ErrorString(r)}");
        }
        finally
        {
            foreach (var p in ptrs) if (p != IntPtr.Zero) Marshal.FreeHGlobal(p);
        }
    }

    public void ObserveDouble(string name) => mpv_observe_property(_ctx, 0, U8(name), (int)Format.Double);
    public void ObserveFlag(string name) => mpv_observe_property(_ctx, 0, U8(name), (int)Format.Flag);
    public void ObserveString(string name) => mpv_observe_property(_ctx, 0, U8(name), (int)Format.String);
    public void ObserveLong(string name) => mpv_observe_property(_ctx, 0, U8(name), (int)Format.Int64);

    private static string ErrorString(int code) => Marshal.PtrToStringUTF8(mpv_error_string(code)) ?? code.ToString();

    private void EventLoop()
    {
        var ctx = _ctx;
        while (!_disposed)
        {
            var evPtr = mpv_wait_event(ctx, 1.0);
            if (evPtr == IntPtr.Zero) continue;
            var ev = Marshal.PtrToStructure<MpvEvent>(evPtr);
            if (ev.event_id == EventId.None) continue;
            try
            {
                switch (ev.event_id)
                {
                    case EventId.Shutdown:
                        Event?.Invoke(ev.event_id, 0);
                        return;
                    case EventId.PropertyChange:
                        var prop = Marshal.PtrToStructure<MpvEventProperty>(ev.data);
                        var name = Marshal.PtrToStringUTF8(prop.name) ?? "";
                        object? value = null;
                        if (prop.data != IntPtr.Zero)
                        {
                            value = prop.format switch
                            {
                                Format.Double => Marshal.PtrToStructure<double>(prop.data),
                                Format.Flag => Marshal.ReadInt32(prop.data) != 0,
                                Format.Int64 => Marshal.ReadInt64(prop.data),
                                Format.String => Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(prop.data)),
                                _ => null,
                            };
                        }
                        PropertyChanged?.Invoke(name, value);
                        break;
                    case EventId.LogMessage:
                        var lm = Marshal.PtrToStructure<MpvEventLogMessage>(ev.data);
                        LogMessage?.Invoke(Marshal.PtrToStringUTF8(lm.prefix) ?? "", Marshal.PtrToStringUTF8(lm.level) ?? "", (Marshal.PtrToStringUTF8(lm.text) ?? "").TrimEnd());
                        break;
                    case EventId.EndFile:
                        var ef = Marshal.PtrToStructure<MpvEventEndFile>(ev.data);
                        Event?.Invoke(ev.event_id, ef.reason);
                        break;
                    default:
                        Event?.Invoke(ev.event_id, 0);
                        break;
                }
            }
            catch (Exception ex)
            {
                Core.Log.Error("mpv event handler", ex);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var ctx = _ctx;
        _ctx = IntPtr.Zero;
        if (ctx != IntPtr.Zero)
        {
            mpv_wakeup(ctx);
            _eventThread?.Join(2000);
            mpv_terminate_destroy(ctx);
        }
    }
}
