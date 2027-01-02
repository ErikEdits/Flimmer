using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Flimmer.Core;

namespace Flimmer;

public partial class App : Application
{
    private Mutex? _single;
    public static Tray? Tray { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        _single = new Mutex(true, Branding.AppName + ".SingleInstance." + Environment.UserName, out var first);
        if (!first && e.Args.Contains("--neustart"))
        {
            // restart from the plugin page: the old Flimmer is still closing
            try { first = _single.WaitOne(TimeSpan.FromSeconds(20)); }
            catch (AbandonedMutexException) { first = true; }
        }
        if (!first && Environment.GetEnvironmentVariable("FLIMMER_HOME") == null)
        {
            SingleInstance.SignalExisting();
            Shutdown();
            return;
        }
        SingleInstance.Listen(() => Dispatcher.Invoke(() => (MainWindow as MainWindow)?.BringToFront()));

        DispatcherUnhandledException += OnUiException;
        AppDomain.CurrentDomain.UnhandledException += (_, a) => Log.Error("Unhandled", a.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, a) => { Log.Error("Unobserved task", a.Exception); a.SetObserved(); };

        base.OnStartup(e);
        AppState.Init();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Log.Info("exit: process exit");
        Log.Info($"Flimmer {JellyfinApi.ClientVersion} starting, data {Paths.Root}");
        if (e.Args.Length >= 2 && e.Args[0] == "--selftest")
        {
            if (e.Args[1].StartsWith("plugins")) Core.Plugins.PluginManager.Init(e.Args);
            var phase = e.Args[1];
            Dispatcher.BeginInvoke(async () =>
            {
                var code = await SelfTest.RunAsync(phase);
                // same clean-up as a normal exit
                Core.Plugins.PluginManager.StopAll();
                DownloadManager.Stop();
                ServerSocket.Stop();
                Flimmer.Player.MusicPlayer.Shutdown();
                Log.Info("exit: self test done, shutting down");
                Shutdown(code);
            });
            return;
        }
        UiScale.Instance.PosterWidth = AppState.Device.PosterSize;
        // plugins start before the window is built: their colours, texts and pages are there from the beginning
        Core.Plugins.PluginManager.Init(e.Args);
        _ = Task.Run(() => ImageCache.Trim((long)AppState.Device.ImageCacheMb * 1024 * 1024));

        var win = new MainWindow();
        MainWindow = win;
        Tray = new Tray(win);
        Gamepad.Start();
        Autostart.Apply(AppState.Device.StartWithWindows);
        if (e.Args.Contains("--background"))
        {
            // started with Windows: only the tray icon; the window loads (login, Discord status) hidden
            Log.Info("start in the background (tray)");
            win.ShowActivated = false;
            win.ShowInTaskbar = false;
            win.WindowState = WindowState.Minimized;
            win.Show();
            win.Hide();
        }
        else win.Show();
    }

    private void OnUiException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("UI exception", e.Exception);
        e.Handled = true;
        var msg = e.Exception is ApiException api ? api.Message : Loc.T("Err.Unexpected") + "\n\n" + e.Exception.Message;
        MessageBox.Show(msg, Branding.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    public static void Quit()
    {
        Core.Plugins.PluginManager.StopAll();
        DownloadManager.Stop();
        ServerSocket.Stop();
        Flimmer.Player.MusicPlayer.Shutdown();
        Tray?.Dispose();
        _ = DiscordRpc.ClearAsync();
        Current.Shutdown();
    }

    /// <summary>Starts Flimmer again (plugin updates). The new process waits until this one has ended.</summary>
    public static void Restart()
    {
        var exe = Environment.ProcessPath;
        if (exe == null) return;
        Log.Info("restart requested");
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false };
            psi.ArgumentList.Add("--neustart");
            System.Diagnostics.Process.Start(psi);
        }
        catch (Exception ex)
        {
            Log.Warn("restart: " + ex.Message);
            return;
        }
        try { ((App)Current)._single?.ReleaseMutex(); } catch (ApplicationException) { } // not owned (test profile)
        if (Current.MainWindow is MainWindow w) w.Quit();
        else Quit();
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool TerminateProcess(IntPtr process, uint exitCode);

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Info("exit: OnExit");
        Tray?.Dispose();
        base.OnExit(e);
        Log.Info("exit: OnExit done");
        // Everything is saved at this point. Unloading the native parts (Windows PDF renderer, libmpv)
        // after the app has finished sometimes ends the process with 0xC0000409, so it is ended here directly.
        TerminateProcess(GetCurrentProcess(), (uint)e.ApplicationExitCode);
    }
}
