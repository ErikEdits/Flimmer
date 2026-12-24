using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Flimmer.Core;
using Microsoft.Win32;

namespace Flimmer.Views;

/// <summary>Full-window views in the player layer (photo viewer, book reader) that take the keyboard.</summary>
public interface ILayerView
{
    void OnKey(KeyEventArgs e);
    void Close();
}

/// <summary>Photo library or one photo folder: sub-folders, then the photos (and home videos). Second tab: all photos by month.</summary>
public sealed class PhotoLibraryPage : MusicPage
{
    private const string PhotoFields = "PrimaryImageAspectRatio,DateCreated,Width,Height,ParentId,Path,ChildCount";
    private readonly BaseItem _folder;
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 6) };
    private readonly StackPanel _content = new();
    private string _tab = "folders";
    private bool _byName;
    private List<BaseItem> _photos = new();

    public string? ViewId { get; }

    public PhotoLibraryPage(BaseItem folder, string? viewId = null)
    {
        _folder = folder;
        ViewId = viewId ?? (folder.Type is "CollectionFolder" or "UserView" ? folder.Id : null);
        var head = new DockPanel();
        var slide = MusicUi.TextButton(Loc.T("Photo.Slideshow"), () => { if (_photos.Count > 0) PhotoViewer.Open(_photos.Where(p => p.Type == "Photo").ToList(), 0, slideshow: true); }, primary: true, glyph: "\uE786");
        DockPanel.SetDock(slide, Dock.Right);
        head.Children.Add(slide);
        head.Children.Add(H1(folder.Name));
        Body.Children.Add(head);
        Body.Children.Add(_tabs);
        Body.Children.Add(_content);
        Loaded += async (_, _) => { if (_content.Children.Count == 0) await ShowAsync(); };
    }

    public async Task SetTabAsync(string tab)
    {
        _tab = tab;
        await ShowAsync();
    }

    private void BuildTabs()
    {
        _tabs.Children.Clear();
        void Tab(string id, string text)
        {
            var b = new Button { Style = MusicUi.S("Ghost"), Content = text, Padding = new Thickness(16, 6, 16, 6), FontWeight = _tab == id ? FontWeights.SemiBold : FontWeights.Normal, Foreground = MusicUi.B(_tab == id ? "Fg" : "Fg2") };
            b.Click += async (_, _) => { _tab = id; await ShowAsync(); };
            _tabs.Children.Add(b);
        }
        Tab("folders", Loc.T("Photo.Folders"));
        Tab("timeline", Loc.T("Photo.Timeline"));
        var sort = new Button { Style = MusicUi.S("Ghost"), Content = Loc.T(_byName ? "Photo.SortName" : "Photo.SortDate"), Padding = new Thickness(16, 6, 16, 6), Foreground = MusicUi.B("Fg2"), Margin = new Thickness(20, 0, 0, 0) };
        sort.Click += async (_, _) => { _byName = !_byName; await ShowAsync(); };
        if (_tab == "folders") _tabs.Children.Add(sort);
    }

    private async Task ShowAsync()
    {
        BuildTabs();
        _content.Children.Clear();
        var api = AppState.Api;
        if (api == null || !AppState.IsOnline)
        {
            _content.Children.Add(Muted(Loc.T("Photo.OnlineOnly")));
            return;
        }
        _content.Children.Add(Muted(Loc.T("Common.Loading")));
        try
        {
            if (_tab == "timeline") await ShowTimelineAsync(api);
            else await ShowFolderAsync(api);
        }
        catch (Exception ex)
        {
            Log.Warn("photos: " + ex.Message);
            _content.Children.Clear();
            _content.Children.Add(Muted(ex.Message));
        }
    }

    private async Task ShowFolderAsync(JellyfinApi api)
    {
        var sort = _byName ? "IsFolder,SortName" : "IsFolder,PremiereDate,DateCreated,SortName";
        var parent = _folder.Id;
        List<BaseItem> items;
        while (true)
        {
            items = (await api.GetAsync<ItemsResult>($"/Items?userId={api.UserId}&parentId={parent}&sortBy={sort}&sortOrder=Ascending&fields={PhotoFields}&enableImageTypes=Primary")).Items;
            // a library whose only child is its root folder: go straight into it
            if (items.Count == 1 && items[0].IsFolder == true && items[0].Type == "Folder") { parent = items[0].Id; continue; }
            break;
        }
        items = items.Select(Items.Decorate).ToList();
        var folders = items.Where(i => i.IsFolder == true).ToList();
        _photos = items.Where(i => i.IsFolder != true).ToList();
        _content.Children.Clear();
        if (folders.Count == 0 && _photos.Count == 0) { _content.Children.Add(Muted(Loc.T("Common.Empty"))); return; }
        if (folders.Count > 0)
        {
            var wrap = new WrapPanel { Margin = new Thickness(-8, 4, 0, 10) };
            foreach (var f in folders) wrap.Children.Add(FolderCard(api, f));
            _content.Children.Add(wrap);
        }
        if (_photos.Count > 0)
        {
            if (folders.Count > 0) _content.Children.Add(H2(string.Format(Loc.T("Photo.Count"), _photos.Count)));
            _content.Children.Add(Grid(_photos, _photos));
        }
    }

    private async Task ShowTimelineAsync(JellyfinApi api)
    {
        var all = (await api.GetAsync<ItemsResult>($"/Items?userId={api.UserId}&parentId={ViewId ?? _folder.Id}&recursive=true&includeItemTypes=Photo,Video&sortBy=PremiereDate,DateCreated&sortOrder=Descending&fields={PhotoFields}&enableImageTypes=Primary&limit=2000")).Items
            .Select(Items.Decorate).ToList();
        _photos = all;
        _content.Children.Clear();
        if (all.Count == 0) { _content.Children.Add(Muted(Loc.T("Common.Empty"))); return; }
        foreach (var month in all.GroupBy(p => Taken(p) is DateTime d ? new DateTime(d.Year, d.Month, 1) : DateTime.MinValue))
        {
            _content.Children.Add(H2(month.Key == DateTime.MinValue ? Loc.T("Photo.NoDate") : month.Key.ToString("MMMM yyyy", Loc.Culture)));
            _content.Children.Add(Grid(month.ToList(), all));
        }
    }

    public static DateTime? Taken(BaseItem p) => p.PremiereDate ?? p.DateCreated;

    private Button FolderCard(JellyfinApi api, BaseItem f)
    {
        const double w = 220, h = 150;
        var img = new Image { Stretch = Stretch.UniformToFill, Width = w, Height = h };
        Img.SetDecodeWidth(img, 330);
        if (f.PosterUrl != null) Img.SetUrl(img, f.PosterUrl);
        else _ = CoverAsync();
        async Task CoverAsync()
        {
            try
            {
                var first = (await api.GetAsync<ItemsResult>($"/Items?userId={api.UserId}&parentId={f.Id}&recursive=true&includeItemTypes=Photo&limit=1&sortBy=SortName&enableImageTypes=Primary")).Items.FirstOrDefault();
                if (first != null && first.ImageTags.TryGetValue("Primary", out var tag)) Img.SetUrl(img, api.ImageUrl(first.Id, "Primary", tag, null, 440));
            }
            catch (Exception ex) { Log.Warn("folder cover: " + ex.Message); }
        }
        var frame = new Border { Width = w, Height = h, CornerRadius = new CornerRadius(8), Background = MusicUi.B("Bg2"), ClipToBounds = true, Child = new Grid { Children = { MusicUi.Glyph("\uE8B7", 40, MusicUi.B("Fg3")), img } } };
        var stack = new StackPanel { Width = w };
        stack.Children.Add(frame);
        stack.Children.Add(new TextBlock { Text = f.Name, Margin = new Thickness(2, 8, 2, 0), TextTrimming = TextTrimming.CharacterEllipsis });
        if (f.ChildCount is int n) stack.Children.Add(new TextBlock { Text = string.Format(Loc.T("Photo.Count"), n), Style = MusicUi.S("Small"), Margin = new Thickness(2, 1, 2, 0) });
        var b = new Button { Style = MusicUi.S("Ghost"), Padding = new Thickness(0), Margin = new Thickness(8), Content = stack, Tag = f };
        b.Click += (_, _) => Nav.Go(new PhotoLibraryPage(f, ViewId));
        return b;
    }

    /// <summary>Photos as tiles of equal height, width from the aspect ratio.</summary>
    private static WrapPanel Grid(List<BaseItem> shown, List<BaseItem> sequence)
    {
        const double h = 170;
        var wrap = new WrapPanel { Margin = new Thickness(-4, 0, 0, 0) };
        var photosOnly = sequence.Where(p => p.Type == "Photo").ToList();
        foreach (var p in shown)
        {
            var ratio = p.PrimaryImageAspectRatio ?? (p.Width > 0 && p.Height > 0 ? (double)p.Width / p.Height.Value : 1.5);
            var w = Math.Clamp(h * ratio, 100, 420);
            var img = new Image { Stretch = Stretch.UniformToFill, Width = w, Height = h };
            Img.SetDecodeWidth(img, (int)(w * 1.5));
            Img.SetUrl(img, p.PosterUrl);
            var g = new Grid { Width = w, Height = h, Background = MusicUi.B("Bg2"), ClipToBounds = true };
            g.Children.Add(img);
            if (p.Type != "Photo")
            {
                g.Children.Add(new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(22), Background = new SolidColorBrush(Color.FromArgb(0xAA, 0, 0, 0)), Child = MusicUi.Glyph("\uE768", 18, Brushes.White) });
                if (p.RunTimeTicks is long t)
                    g.Children.Add(new Border { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(6), Padding = new Thickness(5, 1, 5, 1), CornerRadius = new CornerRadius(4), Background = new SolidColorBrush(Color.FromArgb(0xAA, 0, 0, 0)), Child = new TextBlock { Text = MusicUi.Ticks(t), FontSize = 11, Foreground = Brushes.White } });
            }
            var b = new Button { Style = MusicUi.S("Ghost"), Padding = new Thickness(0), Margin = new Thickness(4), Content = new Border { CornerRadius = new CornerRadius(6), ClipToBounds = true, Child = g }, Tag = p, ToolTip = p.Name };
            var item = p;
            b.Click += (_, _) =>
            {
                if (item.Type == "Photo") PhotoViewer.Open(photosOnly, photosOnly.IndexOf(item));
                else Nav.Play(item);
            };
            wrap.Children.Add(b);
        }
        return wrap;
    }
}

/// <summary>Full-window photo viewer: arrows, zoom with wheel and drag, rotate, slideshow, info, save.</summary>
public sealed class PhotoViewer : Grid, ILayerView
{
    private readonly List<BaseItem> _list;
    private int _index;
    private readonly Image _image = new() { Stretch = Stretch.Uniform, RenderTransformOrigin = new Point(0.5, 0.5) };
    private readonly Image _fade = new() { Stretch = Stretch.Uniform, Opacity = 0 };
    private readonly ScaleTransform _scale = new();
    private readonly TranslateTransform _move = new();
    private readonly RotateTransform _rotate = new();
    private readonly TextBlock _title = new() { Foreground = Brushes.White, FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _sub = new() { Foreground = new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xD0)), FontSize = 12 };
    private readonly Border _top = new() { VerticalAlignment = VerticalAlignment.Top, Padding = new Thickness(12, 8, 12, 8) };
    private readonly Border _info = new() { HorizontalAlignment = HorizontalAlignment.Right, Width = 300, Margin = new Thickness(0, 64, 0, 0), Padding = new Thickness(18), Visibility = Visibility.Collapsed };
    private readonly StackPanel _strip = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Border _stripHost = new() { VerticalAlignment = VerticalAlignment.Bottom, Padding = new Thickness(0, 8, 0, 10) };
    private readonly DispatcherTimer _slide = new();
    private readonly DispatcherTimer _hide = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly Button _playBtn;
    private Point? _drag;
    private int _loadId;

    public static PhotoViewer? Current { get; private set; }
    public int Index => _index;
    public bool SlideshowRunning => _slide.IsEnabled;
    public double Zoom => _scale.ScaleX;

    public static PhotoViewer? Open(List<BaseItem> photos, int index, bool slideshow = false)
    {
        if (photos.Count == 0 || Application.Current.MainWindow is not MainWindow mw) return null;
        Current?.Close();
        var v = new PhotoViewer(photos, Math.Clamp(index, 0, photos.Count - 1));
        Current = v;
        mw.ShowPlayer(v);
        v.Focus();
        if (slideshow) v.ToggleSlideshow();
        return v;
    }

    /// <summary>Opens one photo (e.g. from search) together with the other photos of its folder.</summary>
    public static async Task OpenSingleAsync(BaseItem photo)
    {
        var list = new List<BaseItem> { Items.Decorate(photo) };
        var api = AppState.Api;
        if (api != null && photo.ParentId != null)
        {
            try
            {
                var sib = (await api.GetAsync<ItemsResult>($"/Items?userId={api.UserId}&parentId={photo.ParentId}&includeItemTypes=Photo&sortBy=PremiereDate,DateCreated,SortName&fields=PrimaryImageAspectRatio,DateCreated,Width,Height,ParentId,Path&enableImageTypes=Primary")).Items;
                if (sib.Any(x => x.Id == photo.Id)) list = sib.Select(Items.Decorate).ToList();
            }
            catch (Exception ex) { Log.Warn("photo siblings: " + ex.Message); }
        }
        Open(list, list.FindIndex(x => x.Id == photo.Id));
    }

    private PhotoViewer(List<BaseItem> list, int index)
    {
        _list = list;
        _index = index;
        Background = Brushes.Black;
        Focusable = true;
        ClipToBounds = true;
        _image.RenderTransform = new TransformGroup { Children = { _rotate, _scale, _move } };
        Children.Add(_fade);
        Children.Add(_image);

        var shade = new LinearGradientBrush(Color.FromArgb(0xC0, 0, 0, 0), Color.FromArgb(0, 0, 0, 0), 90);
        _top.Background = shade;
        var bar = new DockPanel();
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(right, Dock.Right);
        Button Btn(string glyph, string tip, Action a)
        {
            var b = MusicUi.IconButton(glyph, tip, a, 16);
            if (b.Content is TextBlock tb) tb.Foreground = Brushes.White;
            right.Children.Add(b);
            return b;
        }
        Btn("\uE71F", Loc.T("Photo.ZoomOut"), () => ZoomBy(1 / 1.25, null));
        Btn("\uE8A3", Loc.T("Photo.ZoomIn"), () => ZoomBy(1.25, null));
        Btn("\uE7AD", Loc.T("Photo.Rotate"), Rotate);
        _playBtn = Btn("\uE786", Loc.T("Photo.Slideshow"), ToggleSlideshow);
        Btn("\uE946", Loc.T("Photo.Info"), () => _info.Visibility = _info.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible);
        Btn("\uE74E", Loc.T("Photo.Save"), Save);
        Btn("\uE740", Loc.T("Player.Fullscreen"), () => (Application.Current.MainWindow as MainWindow)?.ToggleFullscreen());
        Btn("\uE8BB", Loc.T("Player.Close"), Close);
        bar.Children.Add(right);
        var back = MusicUi.IconButton("\uE72B", Loc.T("Nav.Back"), Close, 16);
        if (back.Content is TextBlock bt) bt.Foreground = Brushes.White;
        DockPanel.SetDock(back, Dock.Left);
        bar.Children.Add(back);
        var titles = new StackPanel { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(_title);
        titles.Children.Add(_sub);
        bar.Children.Add(titles);
        _top.Child = bar;
        Children.Add(_top);

        Children.Add(Arrow("\uE76B", HorizontalAlignment.Left, () => Go(-1)));
        Children.Add(Arrow("\uE76C", HorizontalAlignment.Right, () => Go(1)));

        _info.Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x16, 0x16, 0x1E));
        _info.CornerRadius = new CornerRadius(10, 0, 0, 10);
        Children.Add(_info);

        _stripHost.Background = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Color.FromArgb(0xC0, 0, 0, 0), 90);
        _stripHost.Child = new ScrollViewer { Content = _strip, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        if (list.Count > 1) Children.Add(_stripHost);

        _slide.Interval = TimeSpan.FromSeconds(Math.Clamp(AppState.Prefs.PhotoSlideSeconds, 2, 60));
        _slide.Tick += (_, _) => Go(1, wrap: true);
        _hide.Tick += (_, _) => { _hide.Stop(); if (_slide.IsEnabled) SetChrome(false); };

        MouseWheel += (_, e) => ZoomBy(e.Delta > 0 ? 1.2 : 1 / 1.2, e.GetPosition(this));
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) { if (_scale.ScaleX > 1.01) ResetZoom(); else ZoomBy(2.5, e.GetPosition(this)); return; }
            if (_scale.ScaleX > 1.01 && e.OriginalSource == _image) { _drag = e.GetPosition(this); CaptureMouse(); }
        };
        MouseMove += (_, e) =>
        {
            SetChrome(true);
            if (_drag is Point d && e.LeftButton == MouseButtonState.Pressed)
            {
                var p = e.GetPosition(this);
                _move.X += p.X - d.X;
                _move.Y += p.Y - d.Y;
                _drag = p;
            }
        };
        MouseLeftButtonUp += (_, _) => { _drag = null; ReleaseMouseCapture(); };
        Unloaded += (_, _) => { _slide.Stop(); _hide.Stop(); if (Current == this) Current = null; };
        BuildStrip();
        _ = ShowAsync();
    }

    private static Button Arrow(string glyph, HorizontalAlignment side, Action a)
    {
        var b = new Button
        {
            Style = MusicUi.S("Icon"), Width = 52, Height = 52, HorizontalAlignment = side, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12),
            Content = new Border { Width = 46, Height = 46, CornerRadius = new CornerRadius(23), Background = new SolidColorBrush(Color.FromArgb(0x88, 0, 0, 0)), Child = MusicUi.Glyph(glyph, 18, Brushes.White) },
        };
        b.Click += (_, _) => a();
        return b;
    }

    private void SetChrome(bool on)
    {
        var v = on ? Visibility.Visible : Visibility.Collapsed;
        _top.Visibility = v;
        _stripHost.Visibility = _list.Count > 1 ? v : Visibility.Collapsed;
        foreach (var b in Children.OfType<Button>()) b.Visibility = _list.Count > 1 ? v : Visibility.Collapsed;
        Cursor = on ? null : Cursors.None;
        if (on && _slide.IsEnabled) { _hide.Stop(); _hide.Start(); }
    }

    private void BuildStrip()
    {
        _strip.Children.Clear();
        if (_list.Count <= 1) return;
        for (var i = 0; i < _list.Count; i++)
        {
            var p = _list[i];
            var img = new Image { Stretch = Stretch.UniformToFill, Width = 64, Height = 48 };
            Img.SetDecodeWidth(img, 96);
            Img.SetUrl(img, p.PosterUrl);
            var idx = i;
            var b = new Button { Style = MusicUi.S("Ghost"), Padding = new Thickness(0), Margin = new Thickness(3, 0, 3, 0), Content = new Border { BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(4), ClipToBounds = true, Child = img } };
            b.Click += (_, _) => { _index = idx; _ = ShowAsync(); };
            _strip.Children.Add(b);
        }
    }

    private void MarkStrip()
    {
        for (var i = 0; i < _strip.Children.Count; i++)
            if (_strip.Children[i] is Button { Content: Border bd })
            {
                bd.BorderBrush = i == _index ? MusicUi.B("Accent") : Brushes.Transparent;
                bd.Opacity = i == _index ? 1 : 0.6;
                if (i == _index) bd.BringIntoView();
            }
    }

    private string FullUrl(BaseItem p)
    {
        var api = AppState.Api!;
        var w = (int)Math.Min(3840, Math.Max(1280, SystemParameters.PrimaryScreenWidth * 1.5));
        return p.ImageTags.TryGetValue("Primary", out var tag) ? api.ImageUrl(p.Id, "Primary", tag, null, w) : p.PosterUrl ?? "";
    }

    private async Task ShowAsync()
    {
        var id = ++_loadId;
        var p = _list[_index];
        _title.Text = p.Name;
        var parts = new List<string> { $"{_index + 1} / {_list.Count}" };
        if (PhotoLibraryPage.Taken(p) is DateTime d) parts.Add(d.ToLocalTime().ToString("g", Loc.Culture));
        _sub.Text = string.Join(" · ", parts);
        BuildInfo(p);
        MarkStrip();
        ResetZoom();
        _rotate.Angle = 0;
        // low resolution first (usually cached from the grid), then the big image
        var small = await ImageCache.GetAsync(p.PosterUrl, 480);
        if (id != _loadId) return;
        if (small != null && _image.Source == null) _image.Source = small;
        var big = await ImageCache.GetAsync(FullUrl(p));
        if (id != _loadId) return;
        if (big != null || small != null) CrossFade(big ?? small!);
        Preload(_index + 1);
        Preload(_index - 1);
    }

    private void Preload(int i)
    {
        if (i < 0 || i >= _list.Count) return;
        _ = ImageCache.GetAsync(FullUrl(_list[i]));
    }

    private void CrossFade(ImageSource src)
    {
        if (_image.Source == null || ReferenceEquals(_image.Source, src)) { _image.Source = src; return; }
        _fade.Source = _image.Source;
        _fade.Opacity = 1;
        _image.Source = src;
        _image.Opacity = 0;
        var dur = TimeSpan.FromMilliseconds(_slide.IsEnabled ? 700 : 160);
        _image.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, dur));
        _fade.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, dur));
    }

    private void BuildInfo(BaseItem p)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = Loc.T("Photo.Info"), Foreground = Brushes.White, FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) });
        void Row(string label, string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            sp.Children.Add(new TextBlock { Text = label, Foreground = MusicUi.B("Fg3"), FontSize = 11, Margin = new Thickness(0, 6, 0, 0) });
            sp.Children.Add(new TextBlock { Text = value, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap });
        }
        Row(Loc.T("Photo.Name"), p.Name);
        Row(Loc.T("Photo.Taken"), PhotoLibraryPage.Taken(p)?.ToLocalTime().ToString("f", Loc.Culture));
        Row(Loc.T("Photo.Size"), p.Width > 0 && p.Height > 0 ? $"{p.Width} × {p.Height} px ({p.Width * p.Height / 1_000_000.0:0.#} MP)" : null);
        Row(Loc.T("Photo.Camera"), string.Join(" ", new[] { p.CameraMake, p.CameraModel }.Where(x => !string.IsNullOrEmpty(x))));
        var exp = new List<string>();
        if (p.Aperture is double a) exp.Add($"f/{a:0.#}");
        if (p.ExposureTime is double e) exp.Add(e >= 1 ? $"{e:0.#} s" : $"1/{Math.Round(1 / e)} s");
        if (p.FocalLength is double f) exp.Add($"{f:0} mm");
        if (p.IsoSpeedRating is int iso) exp.Add($"ISO {iso}");
        Row(Loc.T("Photo.Exposure"), string.Join(" · ", exp));
        if (p.Latitude is double lat && p.Longitude is double lon)
            Row(Loc.T("Photo.Place"), $"{lat.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture)}, {lon.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture)}");
        Row(Loc.T("Photo.File"), p.Path != null ? System.IO.Path.GetFileName(p.Path) : null);
        _info.Child = sp;
    }

    public void Go(int step, bool wrap = false)
    {
        var n = _index + step;
        if (n < 0 || n >= _list.Count)
        {
            if (!wrap) return;
            n = (n + _list.Count) % _list.Count;
        }
        _index = n;
        _ = ShowAsync();
        if (_slide.IsEnabled) { _slide.Stop(); _slide.Start(); }
    }

    public void ToggleSlideshow()
    {
        if (_slide.IsEnabled)
        {
            _slide.Stop();
            SetChrome(true);
        }
        else
        {
            _slide.Start();
            _hide.Start();
        }
        if (_playBtn.Content is TextBlock tb) tb.Text = _slide.IsEnabled ? "\uE769" : "\uE786";
    }

    private void Rotate() => _rotate.Angle = (_rotate.Angle + 90) % 360;

    private void ResetZoom()
    {
        _scale.ScaleX = _scale.ScaleY = 1;
        _move.X = _move.Y = 0;
    }

    public void ZoomBy(double factor, Point? at)
    {
        var old = _scale.ScaleX;
        var z = Math.Clamp(old * factor, 1, 8);
        if (z <= 1.001) { ResetZoom(); return; }
        // keep the point under the mouse in place
        var c = at ?? new Point(ActualWidth / 2, ActualHeight / 2);
        var cx = c.X - ActualWidth / 2;
        var cy = c.Y - ActualHeight / 2;
        _move.X = cx - (cx - _move.X) * z / old;
        _move.Y = cy - (cy - _move.Y) * z / old;
        _scale.ScaleX = _scale.ScaleY = z;
    }

    private async void Save()
    {
        var p = _list[_index];
        var api = AppState.Api;
        if (api == null) return;
        var ext = System.IO.Path.GetExtension(p.Path ?? "") is { Length: > 0 } e ? e : ".jpg";
        var dlg = new SaveFileDialog { FileName = p.Name + ext, Filter = $"{Loc.T("Photo.Image")} (*{ext})|*{ext}", InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures) };
        if (dlg.ShowDialog() != true) return;
        try
        {
            await using var src = await api.OpenStreamAsync(api.DownloadPath(p.Id), 0, CancellationToken.None);
            await using var dst = File.Create(dlg.FileName);
            await src.CopyToAsync(dst);
            App.Tray?.Notify(Loc.T("Photo.Saved"), dlg.FileName);
        }
        catch (Exception ex)
        {
            Log.Warn("save photo: " + ex.Message);
            MessageBox.Show(ex.Message, "Flimmer");
        }
    }

    public void OnKey(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: if (_scale.ScaleX > 1.01) ResetZoom(); else Close(); break;
            case Key.Right or Key.PageDown: Go(1); break;
            case Key.Left or Key.PageUp: Go(-1); break;
            case Key.Home: _index = 0; _ = ShowAsync(); break;
            case Key.End: _index = _list.Count - 1; _ = ShowAsync(); break;
            case Key.Space: ToggleSlideshow(); break;
            case Key.Add or Key.OemPlus: ZoomBy(1.25, null); break;
            case Key.Subtract or Key.OemMinus: ZoomBy(1 / 1.25, null); break;
            case Key.D0 or Key.NumPad0: ResetZoom(); break;
            case Key.R: Rotate(); break;
            case Key.I: _info.Visibility = _info.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible; break;
            case Key.F or Key.F11: (Application.Current.MainWindow as MainWindow)?.ToggleFullscreen(); break;
            default: return;
        }
        e.Handled = true;
    }

    public void Close()
    {
        _slide.Stop();
        if (Application.Current.MainWindow is MainWindow mw)
        {
            if (mw.IsFullscreen) mw.SetFullscreen(false);
            mw.HidePlayer(this);
        }
        if (Current == this) Current = null;
    }
}
