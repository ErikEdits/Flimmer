using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Windows;
using WinForms = System.Windows.Forms;

namespace Flimmer.Core;

/// <summary>System tray icon with a small menu.</summary>
public sealed class Tray : IDisposable
{
    private readonly WinForms.NotifyIcon _icon;
    private readonly Window _main;

    public Tray(Window main)
    {
        _main = main;
        var iconStream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/flimmer.ico"))!.Stream;
        _icon = new WinForms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(iconStream),
            Text = Branding.AppName,
            Visible = true,
            ContextMenuStrip = new WinForms.ContextMenuStrip(),
        };
        _icon.ContextMenuStrip.Items.Add(Loc.T("Tray.Open"), null, (_, _) => Show());
        _icon.ContextMenuStrip.Items.Add(Loc.T("Tray.PauseDownloads"), null, (s, _) =>
        {
            DownloadManager.Paused = !DownloadManager.Paused;
            if (s is WinForms.ToolStripMenuItem mi) mi.Checked = DownloadManager.Paused;
            if (!DownloadManager.Paused) DownloadManager.Pump(); else DownloadManager.Stop();
        });
        _icon.ContextMenuStrip.Items.Add(new WinForms.ToolStripSeparator());
        _icon.ContextMenuStrip.Items.Add(Loc.T("Tray.Quit"), null, (_, _) => App.Quit());
        _icon.DoubleClick += (_, _) => Show();
        _icon.BalloonTipClicked += (_, _) => Show();
    }

    private void Show() => (_main as MainWindow)?.BringToFront();

    public void Notify(string title, string text)
    {
        try { _icon.ShowBalloonTip(5000, title, text, WinForms.ToolTipIcon.None); }
        catch (Exception ex) { Log.Warn("notify: " + ex.Message); }
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}

/// <summary>"Start with Windows": a value in HKCU\...\Run that starts Flimmer hidden in the tray.</summary>
public static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static void Apply(bool on)
    {
        // test profiles and debugging never touch the real Windows start
        if (Environment.GetEnvironmentVariable("FLIMMER_HOME") != null || System.Diagnostics.Debugger.IsAttached)
        {
            Log.Info($"autostart (test, not written): {(on ? "on" : "off")}");
            return;
        }
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
            var exe = Environment.ProcessPath;
            if (on && exe != null) key.SetValue(Branding.AppName, $"\"{exe}\" --background");
            else if (key.GetValue(Branding.AppName) != null) key.DeleteValue(Branding.AppName);
        }
        catch (Exception ex) { Log.Warn("autostart: " + ex.Message); }
    }
}

/// <summary>Second start of the exe brings the running window to the front.</summary>
public static class SingleInstance
{
    private static string PipeName => Branding.AppName + ".Activate." + Environment.UserName;

    public static void SignalExisting()
    {
        try
        {
            using var c = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            c.Connect(500);
            c.WriteByte(1);
        }
        catch { }
    }

    public static void Listen(Action onActivate)
    {
        var t = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    using var s = new NamedPipeServerStream(PipeName, PipeDirection.In, 1);
                    s.WaitForConnection();
                    s.ReadByte();
                    onActivate();
                }
                catch (Exception ex)
                {
                    Log.Warn("single instance pipe: " + ex.Message);
                    Thread.Sleep(1000);
                }
            }
        }) { IsBackground = true, Name = "single-instance" };
        t.Start();
    }
}

/// <summary>Xbox/XInput controller: d-pad/stick = arrows, A = Enter, B = Escape/Back, X = Space, Start = Space, shoulder = seek.</summary>
public static class Gamepad
{
    [StructLayout(LayoutKind.Sequential)]
    private struct XInputGamepad { public ushort Buttons; public byte LT, RT; public short LX, LY, RX, RY; }
    [StructLayout(LayoutKind.Sequential)]
    private struct XInputState { public uint Packet; public XInputGamepad Pad; }

    [DllImport("xinput1_4.dll")] private static extern int XInputGetState(int index, out XInputState state);
    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    private const byte VK_RETURN = 0x0D, VK_ESCAPE = 0x1B, VK_SPACE = 0x20, VK_LEFT = 0x25, VK_UP = 0x26, VK_RIGHT = 0x27, VK_DOWN = 0x28, VK_BROWSER_BACK = 0xA6, VK_J = 0x4A, VK_L = 0x4C;

    public static void Start()
    {
        var t = new Thread(Loop) { IsBackground = true, Name = "gamepad" };
        t.Start();
    }

    private static void Loop()
    {
        ushort prev = 0;
        var repeatAt = DateTime.MaxValue;
        while (true)
        {
            Thread.Sleep(30);
            int r;
            XInputState st;
            try { r = XInputGetState(0, out st); }
            catch { return; } // no xinput on this system
            if (r != 0) { Thread.Sleep(1000); prev = 0; continue; }
            if (!OurWindowIsActive()) { prev = st.Pad.Buttons; continue; }

            var b = st.Pad.Buttons;
            // left stick as d-pad
            if (st.Pad.LY > 20000) b |= 0x0001;
            if (st.Pad.LY < -20000) b |= 0x0002;
            if (st.Pad.LX < -20000) b |= 0x0004;
            if (st.Pad.LX > 20000) b |= 0x0008;

            var pressed = (ushort)(b & ~prev);
            var dirs = (ushort)(b & 0x000F);
            if (dirs != 0 && (prev & 0x000F) == dirs && DateTime.Now > repeatAt)
            {
                pressed |= dirs;
                repeatAt = DateTime.Now.AddMilliseconds(110);
            }
            else if ((pressed & 0x000F) != 0)
            {
                repeatAt = DateTime.Now.AddMilliseconds(400);
            }
            if (pressed != 0)
            {
                if ((pressed & 0x0001) != 0) Tap(VK_UP);
                if ((pressed & 0x0002) != 0) Tap(VK_DOWN);
                if ((pressed & 0x0004) != 0) Tap(VK_LEFT);
                if ((pressed & 0x0008) != 0) Tap(VK_RIGHT);
                if ((pressed & 0x1000) != 0) Tap(VK_RETURN);       // A
                if ((pressed & 0x2000) != 0) Tap(VK_BROWSER_BACK); // B
                if ((pressed & 0x4000) != 0) Tap(VK_SPACE);        // X
                if ((pressed & 0x0010) != 0) Tap(VK_SPACE);        // Start
                if ((pressed & 0x0020) != 0) Tap(VK_ESCAPE);       // Back/View
                if ((pressed & 0x0100) != 0) Tap(VK_J);            // LB = -10 s
                if ((pressed & 0x0200) != 0) Tap(VK_L);            // RB = +10 s
            }
            prev = b;
        }
    }

    private static bool OurWindowIsActive()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
        return pid == Environment.ProcessId;
    }

    private static void Tap(byte vk)
    {
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, 2, UIntPtr.Zero);
    }
}

public static class Power
{
    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);
    private const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 0x1, ES_DISPLAY_REQUIRED = 0x2;

    /// <summary>Keeps the PC and display awake while video plays.</summary>
    public static void KeepAwake(bool on) =>
        SetThreadExecutionState(on ? ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED : ES_CONTINUOUS);
}
