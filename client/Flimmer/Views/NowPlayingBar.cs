using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Flimmer.Core;
using Flimmer.Player;

namespace Flimmer.Views;

/// <summary>Music bar at the bottom of the main window (the mini player for music).</summary>
public sealed class NowPlayingBar : Border
{
    private readonly Image _cover = new() { Width = 56, Height = 56, Stretch = Stretch.UniformToFill };
    private readonly TextBlock _title = new() { FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 230 };
    private readonly TextBlock _artist = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 230 };
    private readonly Button _play, _shuffle, _repeat, _radio;
    private readonly Slider _seek = new() { Minimum = 0, Maximum = 1, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center, Focusable = false };
    private readonly Slider _volume = new() { Minimum = 0, Maximum = 150, Width = 96, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center, Focusable = false };
    private readonly TextBlock _time = new() { FontSize = 12, Width = 44, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _dur = new() { FontSize = 12, Width = 44, VerticalAlignment = VerticalAlignment.Center };
    private bool _dragging;
    private double _lastVolume = 80;

    public NowPlayingBar()
    {
        Background = MusicUi.B("Bg1");
        BorderBrush = MusicUi.B("Line");
        BorderThickness = new Thickness(0, 1, 0, 0);
        Padding = new Thickness(14, 8, 14, 8);
        Visibility = Visibility.Collapsed;
        _artist.Foreground = MusicUi.B("Fg2");
        _time.Foreground = _dur.Foreground = MusicUi.B("Fg3");

        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 220 });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 220 });

        // left: cover + title/artist (click opens "now playing")
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new Border { Width = 56, Height = 56, CornerRadius = new CornerRadius(6), ClipToBounds = true, Background = MusicUi.B("Bg2"), Child = _cover });
        var texts = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(_title);
        texts.Children.Add(_artist);
        left.Children.Add(texts);
        var leftButton = new Button { Style = MusicUi.S("Ghost"), Content = left, Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Left, ToolTip = Loc.T("Music.NowPlaying") };
        leftButton.Click += (_, _) => Nav.Go(new NowPlayingPage());
        g.Children.Add(leftButton);

        // center: controls + seek bar
        var center = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        _shuffle = MusicUi.IconButton("\uE8B1", Loc.T("Music.Shuffle"), MusicPlayer.ToggleShuffle, 14);
        row.Children.Add(_shuffle);
        row.Children.Add(MusicUi.IconButton("\uE892", Loc.T("Music.Prev"), MusicPlayer.Previous));
        _play = new Button
        {
            Style = MusicUi.S("Icon"), Width = 40, Height = 40, Margin = new Thickness(8, 0, 8, 0), Background = MusicUi.B("Fg"),
            Content = MusicUi.Glyph("\uE768", 16, MusicUi.B("Bg0")), ToolTip = Loc.T("Player.Play"),
        };
        _play.Click += (_, _) => MusicPlayer.TogglePause();
        row.Children.Add(_play);
        row.Children.Add(MusicUi.IconButton("\uE893", Loc.T("Music.Next"), MusicPlayer.Next));
        _repeat = MusicUi.IconButton("\uE8EE", Loc.T("Music.Repeat"), MusicPlayer.CycleRepeat, 14);
        row.Children.Add(_repeat);
        center.Children.Add(row);
        var seekRow = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        DockPanel.SetDock(_time, Dock.Left);
        DockPanel.SetDock(_dur, Dock.Right);
        seekRow.Children.Add(_time);
        seekRow.Children.Add(_dur);
        _seek.Margin = new Thickness(10, 0, 10, 0);
        seekRow.Children.Add(_seek);
        center.Children.Add(seekRow);
        Grid.SetColumn(center, 1);
        g.Children.Add(center);

        _seek.PreviewMouseLeftButtonDown += (_, _) => _dragging = true;
        _seek.PreviewMouseLeftButtonUp += (_, _) =>
        {
            MusicPlayer.Seek(_seek.Value);
            _dragging = false;
        };
        _seek.ValueChanged += (_, e) => { if (_dragging) _time.Text = MusicUi.Time(e.NewValue); };

        // right: radio, lyrics, queue, volume, close
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        _radio = MusicUi.IconButton("\uE93E", Loc.T("Music.Radio"), MusicPlayer.ToggleRadio, 14);
        right.Children.Add(_radio);
        right.Children.Add(MusicUi.IconButton("\uE7F0", Loc.T("Music.Lyrics"), () => Nav.Go(new NowPlayingPage("lyrics")), 14));
        right.Children.Add(MusicUi.IconButton("\uE8FD", Loc.T("Music.Queue"), () => Nav.Go(new NowPlayingPage("queue")), 14));
        right.Children.Add(MusicUi.IconButton("\uE9E9", Loc.T("Music.Equalizer"), () => Nav.Go(new NowPlayingPage("eq")), 14));
        var mute = MusicUi.IconButton("\uE767", Loc.T("Key.Mute"), () =>
        {
            if (_volume.Value > 0) { _lastVolume = _volume.Value; _volume.Value = 0; }
            else _volume.Value = _lastVolume > 0 ? _lastVolume : 80;
            MusicPlayer.SetVolume(_volume.Value, save: true);
        }, 14);
        right.Children.Add(mute);
        _volume.Value = MusicPlayer.Volume;
        _volume.ValueChanged += (_, e) =>
        {
            MusicPlayer.SetVolume(e.NewValue);
            ((TextBlock)mute.Content).Text = e.NewValue <= 0 ? "\uE74F" : "\uE767";
            _volume.ToolTip = $"{e.NewValue:0} %";
        };
        _volume.PreviewMouseLeftButtonUp += (_, _) => AppState.SavePrefs();
        _volume.PreviewMouseWheel += (_, e) => { _volume.Value = Math.Clamp(_volume.Value + (e.Delta > 0 ? 5 : -5), 0, 150); e.Handled = true; AppState.SavePrefs(); };
        right.Children.Add(_volume);
        right.Children.Add(MusicUi.IconButton("\uE711", Loc.T("Music.Stop"), MusicPlayer.Stop, 12));
        Grid.SetColumn(right, 2);
        g.Children.Add(right);
        Child = g;
        ItemContextMenu.Attach(this);

        Loaded += (_, _) =>
        {
            MusicPlayer.StateChanged += Refresh;
            MusicPlayer.QueueChanged += Refresh;
            MusicPlayer.PositionChanged += OnPosition;
            Refresh();
        };
        Unloaded += (_, _) =>
        {
            MusicPlayer.StateChanged -= Refresh;
            MusicPlayer.QueueChanged -= Refresh;
            MusicPlayer.PositionChanged -= OnPosition;
        };
    }

    private void Refresh()
    {
        var c = MusicPlayer.Current;
        Visibility = c != null ? Visibility.Visible : Visibility.Collapsed;
        if (c == null) return;
        Tag = c; // right-click menu
        var d = Items.Decorate(c);
        Img.SetDecodeWidth(_cover, 112);
        Img.SetUrl(_cover, d.PosterUrl);
        _title.Text = c.Name;
        _artist.Text = string.Join(", ", c.Artists ?? new());
        var playing = MusicPlayer.IsPlaying;
        ((TextBlock)_play.Content).Text = playing ? "\uE769" : "\uE768";
        _play.ToolTip = Loc.T(playing ? "Player.Pause" : "Player.Play");
        var accent = MusicUi.B("Accent");
        var off = MusicUi.B("Fg2");
        ((TextBlock)_shuffle.Content).Foreground = MusicPlayer.Shuffle ? accent : off;
        ((TextBlock)_radio.Content).Foreground = MusicPlayer.Radio ? accent : off;
        _radio.ToolTip = Loc.T(MusicPlayer.Radio ? "Music.RadioOn" : "Music.Radio");
        var rep = (TextBlock)_repeat.Content;
        rep.Text = MusicPlayer.Repeat == RepeatMode.One ? "\uE8ED" : "\uE8EE";
        rep.Foreground = MusicPlayer.Repeat == RepeatMode.Off ? off : accent;
        _repeat.ToolTip = Loc.T(MusicPlayer.Repeat switch { RepeatMode.All => "Music.RepeatAll", RepeatMode.One => "Music.RepeatOne", _ => "Music.RepeatOff" });
        OnPosition();
    }

    private void OnPosition()
    {
        if (_dragging) return;
        var dur = MusicPlayer.Duration;
        _seek.Maximum = dur > 0 ? dur : 1;
        _seek.Value = Math.Min(MusicPlayer.Position, _seek.Maximum);
        _time.Text = MusicUi.Time(MusicPlayer.Position);
        _dur.Text = MusicUi.Time(dur);
    }
}
