using System.Windows;
using System.Windows.Input;

namespace Flimmer.Player;

/// <summary>Transparent window above the mpv video surface: it draws the controls and receives mouse/keyboard input.</summary>
public partial class ControlsOverlay : Window
{
    private readonly PlayerView _p;

    public ControlsOverlay(PlayerView player, Window owner)
    {
        InitializeComponent();
        _p = player;
        Owner = owner;
        PreviewKeyDown += (_, e) => _p.OnKey(e);
        MouseMove += (_, e) => _p.OnUserActivity();
        MouseWheel += (_, e) => { _p.OnWheel(e.Delta); e.Handled = true; };
        MouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource == Root || e.OriginalSource == this) _p.OnVideoClick(e.ClickCount);
        };
        MouseLeftButtonDown += (_, e) =>
        {
            if ((e.OriginalSource == Root || e.OriginalSource == this) && e.ClickCount == 2) _p.ToggleFullscreen();
        };
        Deactivated += (_, _) => _p.OnUserActivity();
    }

    private void Close_Click(object s, RoutedEventArgs e) => _p.Close();
    private void Pip_Click(object s, RoutedEventArgs e) => _p.TogglePip();
    private void Skip_Click(object s, RoutedEventArgs e) => _p.SkipSegment();
    private void NextNow_Click(object s, RoutedEventArgs e) => _p.PlayNext(user: true);
    private void NextCancel_Click(object s, RoutedEventArgs e) => _p.CancelNextCountdown();
    private void Prev_Click(object s, RoutedEventArgs e) => _p.PlayPrevious();
    private void Next_Click(object s, RoutedEventArgs e) => _p.PlayNext(user: true);
    private void Back10_Click(object s, RoutedEventArgs e) => _p.SeekRelative(-10);
    private void Fwd10_Click(object s, RoutedEventArgs e) => _p.SeekRelative(30);
    private void PlayPause_Click(object s, RoutedEventArgs e) => _p.TogglePause();
    private void Mute_Click(object s, RoutedEventArgs e) => _p.ToggleMute();
    private void Volume_Changed(object s, RoutedPropertyChangedEventArgs<double> e) { if (IsLoaded) _p.SetVolume(e.NewValue, fromSlider: true); }
    private void Audio_Click(object s, RoutedEventArgs e) => _p.ShowAudioMenu((FrameworkElement)s);
    private void Subs_Click(object s, RoutedEventArgs e) => _p.ShowSubtitleMenu((FrameworkElement)s);
    private void Settings_Click(object s, RoutedEventArgs e) => _p.ShowSettingsMenu((FrameworkElement)s);
    private void Fullscreen_Click(object s, RoutedEventArgs e) => _p.ToggleFullscreen();

    private bool _seeking;

    private void Seek_MouseDown(object s, MouseButtonEventArgs e)
    {
        _seeking = true;
        SeekArea.CaptureMouse();
        _p.PreviewSeek(e.GetPosition(SeekArea).X / SeekArea.ActualWidth, dragging: true);
    }

    private void Seek_MouseMove(object s, MouseEventArgs e)
    {
        var frac = Math.Clamp(e.GetPosition(SeekArea).X / Math.Max(1, SeekArea.ActualWidth), 0, 1);
        _p.ShowPreview(frac, e.GetPosition(SeekArea).X);
        if (_seeking) _p.PreviewSeek(frac, dragging: true);
    }

    private void Seek_MouseUp(object s, MouseButtonEventArgs e)
    {
        if (!_seeking) return;
        _seeking = false;
        SeekArea.ReleaseMouseCapture();
        _p.PreviewSeek(Math.Clamp(e.GetPosition(SeekArea).X / Math.Max(1, SeekArea.ActualWidth), 0, 1), dragging: false);
    }

    private void Seek_MouseLeave(object s, MouseEventArgs e)
    {
        if (!_seeking) PreviewBox.Visibility = Visibility.Collapsed;
    }
}
