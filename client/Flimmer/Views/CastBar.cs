using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Flimmer.Core;
using Flimmer.Core.Cast;

namespace Flimmer.Views;

/// <summary>Remote bar at the bottom while something plays on a TV / Chromecast.</summary>
public sealed class CastBar : Border
{
    private readonly Image _cover = new() { Width = 40, Height = 56, Stretch = Stretch.UniformToFill };
    private readonly TextBlock _title = new() { FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 260 };
    private readonly TextBlock _sub = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 260 };
    private readonly TextBlock _device = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 260 };
    private readonly Button _play, _prev, _next;
    private readonly Slider _seek = new() { Minimum = 0, Maximum = 1, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center, Focusable = false };
    private readonly Slider _volume = new() { Minimum = 0, Maximum = 100, Width = 96, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center, Focusable = false };
    private readonly TextBlock _time = new() { FontSize = 12, Width = 52, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _dur = new() { FontSize = 12, Width = 52, VerticalAlignment = VerticalAlignment.Center };
    private bool _dragging, _volumeByUser;
    private string? _shownId;

    public CastBar()
    {
        Background = MusicUi.B("Bg1");
        BorderBrush = MusicUi.B("Accent");
        BorderThickness = new Thickness(0, 2, 0, 0);
        Padding = new Thickness(14, 8, 14, 8);
        Visibility = Visibility.Collapsed;
        _sub.Foreground = MusicUi.B("Fg2");
        _device.Foreground = MusicUi.B("Accent");
        _time.Foreground = _dur.Foreground = MusicUi.B("Fg3");

        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 240 });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 200 });

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new Border { Width = 40, Height = 56, CornerRadius = new CornerRadius(4), ClipToBounds = true, Background = MusicUi.B("Bg2"), Child = _cover });
        var texts = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(_device);
        texts.Children.Add(_title);
        texts.Children.Add(_sub);
        left.Children.Add(texts);
        var leftButton = new Button { Style = MusicUi.S("Ghost"), Content = left, Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Left };
        leftButton.Click += (_, _) => { if (CastSession.Current is { } c) Nav.Open(c); };
        g.Children.Add(leftButton);

        var center = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        _prev = MusicUi.IconButton("\uE892", Loc.T("Player.Prev"), () => _ = CastSession.NextAsync(-1));
        row.Children.Add(MusicUi.IconButton("\uED3C", "-10 s", () => _ = CastSession.SeekAsync(CastSession.Status.Position - 10), 14));
        row.Children.Add(_prev);
        _play = new Button
        {
            Style = MusicUi.S("Icon"), Width = 40, Height = 40, Margin = new Thickness(8, 0, 8, 0), Background = MusicUi.B("Fg"),
            Content = MusicUi.Glyph("\uE768", 16, MusicUi.B("Bg0")),
        };
        _play.Click += (_, _) => _ = CastSession.TogglePauseAsync();
        row.Children.Add(_play);
        _next = MusicUi.IconButton("\uE893", Loc.T("Player.Next"), () => _ = CastSession.NextAsync(1));
        row.Children.Add(_next);
        row.Children.Add(MusicUi.IconButton("\uED3D", "+30 s", () => _ = CastSession.SeekAsync(CastSession.Status.Position + 30), 14));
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
        _seek.PreviewMouseLeftButtonUp += (_, _) => { _ = CastSession.SeekAsync(_seek.Value); _dragging = false; };
        _seek.ValueChanged += (_, e) => { if (_dragging) _time.Text = MusicUi.Time(e.NewValue); };

        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(MusicUi.Glyph("\uE767", 14, MusicUi.B("Fg2")));
        _volume.Margin = new Thickness(6, 0, 10, 0);
        _volume.PreviewMouseLeftButtonDown += (_, _) => _volumeByUser = true;
        _volume.PreviewMouseLeftButtonUp += (_, _) => { _ = CastSession.SetVolumeAsync((int)_volume.Value); _volumeByUser = false; };
        right.Children.Add(_volume);
        right.Children.Add(MusicUi.IconButton("\uE71A", Loc.T("Cast.Stop"), () => _ = CastSession.StopAsync(), 14));
        Grid.SetColumn(right, 2);
        g.Children.Add(right);
        Child = g;

        Loaded += (_, _) => { CastSession.Changed += Refresh; Refresh(); };
        Unloaded += (_, _) => CastSession.Changed -= Refresh;
    }

    private void Refresh()
    {
        var c = CastSession.Current;
        Visibility = CastSession.Device != null && c != null ? Visibility.Visible : Visibility.Collapsed;
        if (c == null) return;
        var st = CastSession.Status;
        if (_shownId != c.Id)
        {
            _shownId = c.Id;
            var d = Items.Decorate(c);
            Img.SetDecodeWidth(_cover, 80);
            Img.SetUrl(_cover, d.PosterUrl);
            _title.Text = c.IsEpisode ? c.SeriesName ?? c.Name : c.Name;
            _sub.Text = c.IsEpisode ? $"{c.EpisodeLabel} · {c.Name}" : c.ProductionYear?.ToString() ?? "";
        }
        var state = st.State switch
        {
            CastState.Loading => Loc.T("Cast.Loading"),
            CastState.Buffering => Loc.T("Cast.Buffering"),
            CastState.Paused => Loc.T("Cast.Paused"),
            _ => "",
        };
        _device.Text = string.Format(Loc.T("Cast.On"), CastSession.Device?.Name) + (state.Length > 0 ? " · " + state : "")
                       + (CastSession.LastError != null ? " · " + CastSession.LastError : "");
        ((TextBlock)_play.Content).Text = st.State == CastState.Playing ? "\uE769" : "\uE768";
        _play.ToolTip = st.State == CastState.Playing ? Loc.T("Player.Pause") : Loc.T("Player.Play");
        _prev.IsEnabled = CastSession.HasPrev;
        _next.IsEnabled = CastSession.HasNext;
        if (!_dragging)
        {
            _seek.Maximum = Math.Max(1, st.Duration);
            _seek.Value = Math.Clamp(st.Position, 0, _seek.Maximum);
            _time.Text = MusicUi.Time(st.Position);
        }
        _dur.Text = MusicUi.Time(st.Duration);
        if (!_volumeByUser && st.Volume is int v) _volume.Value = v;
    }
}
