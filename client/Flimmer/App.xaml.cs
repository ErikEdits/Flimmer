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
        _single = new Mutex(true, "Flimmer.SingleInstance." + Environment.UserName, out var first);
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
        Log.Info($"Flimmer {JellyfinApi.ClientVersion} starting, data {Paths.Root}");
        if (e.Args.Length >= 2 && e.Args[0] == "--selftest")
        {
            var phase = e.Args[1];
            Dispatcher.BeginInvoke(async () => Shutdown(await SelfTest.RunAsync(phase)));
            return;
        }
        UiScale.Instance.PosterWidth = AppState.Device.PosterSize;
        _ = Task.Run(() => ImageCache.Trim((long)AppState.Device.ImageCacheMb * 1024 * 1024));

        var win = new MainWindow();
        MainWindow = win;
        Tray = new Tray(win);
        Gamepad.Start();
        win.Show();
    }

    private void OnUiException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("UI exception", e.Exception);
        e.Handled = true;
        var msg = e.Exception is ApiException api ? api.Message : Loc.T("Err.Unexpected") + "\n\n" + e.Exception.Message;
        MessageBox.Show(msg, "Flimmer", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    public static void Quit()
    {
        DownloadManager.Stop();
        Flimmer.Player.MusicPlayer.Shutdown();
        Tray?.Dispose();
        _ = DiscordRpc.ClearAsync();
        Current.Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Tray?.Dispose();
        base.OnExit(e);
    }
}
