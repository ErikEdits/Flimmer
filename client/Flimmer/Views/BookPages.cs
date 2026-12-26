using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;
using Flimmer.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Flimmer.Views;

/// <summary>Book details: cover, author, progress, read / continue, download.</summary>
public sealed class BookPage : MusicPage
{
    private BaseItem _book;

    public BookPage(BaseItem book)
    {
        _book = book;
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (AppState.IsOnline && AppState.Api != null)
        {
            try { _book = Items.Decorate(await AppState.Api.GetItemAsync(_book.Id)); }
            catch (Exception ex) { Log.Warn("book: " + ex.Message); }
        }
        else if (OfflineStore.Get(_book.Id) is { } d) _book = Items.Decorate(d.Item);
        Build();
    }

    private void Build()
    {
        Body.Children.Clear();
        var b = _book;
        var row = new DockPanel();
        var img = new Image { Stretch = Stretch.UniformToFill, Width = 220, Height = 330 };
        Img.SetDecodeWidth(img, 330);
        Img.SetUrl(img, b.PosterUrl);
        var cover = new Border { Width = 220, Height = 330, CornerRadius = new CornerRadius(8), Background = MusicUi.B("Bg2"), ClipToBounds = true, Margin = new Thickness(0, 0, 28, 0), VerticalAlignment = VerticalAlignment.Top,
            Child = new Grid { Children = { MusicUi.Glyph("\uE82D", 54, MusicUi.B("Fg3")), img } } };
        DockPanel.SetDock(cover, Dock.Left);
        row.Children.Add(cover);
        var info = new StackPanel();
        info.Children.Add(H1(b.Name));
        var authors = b.People.Where(p => p.Type is "Author" or "Writer").Select(p => p.Name).ToList();
        if (authors.Count == 0 && b.AlbumArtist != null) authors.Add(b.AlbumArtist);
        var meta = new List<string>();
        if (authors.Count > 0) meta.Add(string.Join(", ", authors));
        if (b.ProductionYear is int y) meta.Add(y.ToString());
        meta.Add(BookReader.FormatName(b));
        info.Children.Add(Muted(string.Join(" · ", meta)));
        var pos = BookReader.SavedPosition(b);
        if (b.UserData?.Played == true) info.Children.Add(Muted(Loc.T("Book.Finished")));
        else if (pos > 0) info.Children.Add(Muted(BookReader.PositionText(b, pos)));
        var buttons = new WrapPanel { Margin = new Thickness(0, 14, 0, 10) };
        buttons.Children.Add(MusicUi.TextButton(Loc.T(pos > 0 && b.UserData?.Played != true ? "Book.Continue" : "Book.Read"), () => BookReader.Open(b), primary: true, glyph: "\uE736"));
        if (pos > 0 || b.UserData?.Played == true) buttons.Children.Add(MusicUi.TextButton(Loc.T("Book.FromStart"), () => BookReader.Open(b, fromStart: true), glyph: "\uE72C"));
        if (AppState.IsOnline)
        {
            var dl = OfflineStore.Get(b.Id);
            buttons.Children.Add(dl == null
                ? MusicUi.TextButton(Loc.T("Menu.Download"), async () => { await ItemActions.DownloadAsync(b); Build(); }, glyph: "\uE896")
                : MusicUi.TextButton(dl.FileAvailable ? Loc.T("Common.Offline") : Loc.T("Dl.Queued"), () => Nav.Go(new DownloadsPage()), glyph: "\uE73E"));
            var read = b.UserData?.Played == true;
            buttons.Children.Add(MusicUi.TextButton(Loc.T(read ? "Book.MarkUnread" : "Book.MarkRead"), async () =>
            {
                try
                {
                    if (read) await AppState.Api!.MarkUnplayedAsync(b.Id); else await AppState.Api!.MarkPlayedAsync(b.Id);
                    await LoadAsync();
                }
                catch (Exception ex) { Log.Warn("mark book: " + ex.Message); }
            }, glyph: read ? "\uE7A7" : "\uE73E"));
        }
        info.Children.Add(buttons);
        if (!string.IsNullOrWhiteSpace(b.Overview)) info.Children.Add(new TextBlock { Text = b.Overview, TextWrapping = TextWrapping.Wrap, Foreground = MusicUi.B("Fg2"), MaxWidth = 760, LineHeight = 22 });
        row.Children.Add(info);
        Body.Children.Add(row);
    }
}

/// <summary>Reads books in the player layer: EPUB (WebView2), PDF (Windows PDF renderer) and comics (CBZ/CBR/CB7).</summary>
public sealed class BookReader : DockPanel, ILayerView
{
    public static BookReader? Current { get; private set; }
    private static readonly string[] ImageExt = { ".jpg", ".jpeg", ".png", ".webp", ".gif", ".bmp" };

    private readonly BaseItem _book;
    private readonly bool _fromStart;
    private readonly Grid _stage = new() { Background = Brushes.Black };
    private readonly TextBlock _title = new() { Foreground = Brushes.White, FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _where = new() { Foreground = new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xD0)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) };
    private readonly Slider _slider = new() { Minimum = 0, Maximum = 1, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0), IsMoveToPointEnabled = true };
    private readonly StackPanel _tools = new() { Orientation = Orientation.Horizontal };
    private readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromSeconds(4) };
    private bool _sliderBusy;
    private bool _closed;

    // paged formats (PDF, comics)
    private IPageSource? _pages;
    private int _page;
    private readonly Image _left = new() { Stretch = Stretch.Uniform };
    private readonly Image _right = new() { Stretch = Stretch.Uniform };
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
    private bool _fitWidth;

    // EPUB
    private WebView2? _web;
    private Epub? _epub;
    private int _chapter;
    private double _chapterFraction;

    /// <summary>Position in the book, saved as "PlaybackPositionTicks" (one second per page; EPUB: chapter*1000 + per mille).</summary>
    public long Position { get; private set; }
    public int PageCount => _pages?.Count ?? 0;
    public int Page => _page;
    public int Chapter => _chapter;
    public int ChapterCount => _epub?.Spine.Count ?? 0;
    public string Kind { get; private set; } = "";
    public string? Error { get; private set; }
    public bool Ready { get; private set; }

    public static BookReader? Open(BaseItem book, bool fromStart = false)
    {
        if (Application.Current.MainWindow is not MainWindow mw) return null;
        Current?.Close();
        var r = new BookReader(book, fromStart);
        Current = r;
        mw.ShowPlayer(r);
        r.Focus();
        return r;
    }

    public static string FormatName(BaseItem b) => Ext(b) switch
    {
        ".epub" => "EPUB",
        ".pdf" => "PDF",
        ".cbz" or ".cbr" or ".cb7" or ".cbt" => Loc.T("Book.Comic"),
        var e when e.Length > 1 => e[1..].ToUpperInvariant(),
        _ => Loc.T("Book.Book"),
    };

    private static string Ext(BaseItem b)
    {
        var e = Path.GetExtension(b.Path ?? "").ToLowerInvariant();
        if (e.Length > 0) return e;
        return b.Container is { Length: > 0 } c ? "." + c.Split(',')[0].ToLowerInvariant() : "";
    }

    public static long SavedPosition(BaseItem b)
    {
        if (OfflineStore.Data.Progress.TryGetValue(b.Id, out var p) && (p.Dirty || b.UserData == null)) return p.PositionTicks / TimeSpan.TicksPerSecond;
        return (b.UserData?.PlaybackPositionTicks ?? 0) / TimeSpan.TicksPerSecond;
    }

    public static string PositionText(BaseItem b, long pos) => Ext(b) == ".epub"
        ? string.Format(Loc.T("Book.AtChapter"), pos / 1000 + 1)
        : string.Format(Loc.T("Book.AtPage"), pos + 1);

    private BookReader(BaseItem book, bool fromStart, bool start = true)
    {
        _book = book;
        _fromStart = fromStart;
        Background = Brushes.Black;
        Focusable = true;
        var bar = new DockPanel { Background = MusicUi.B("Bg1"), Height = 52 };
        var close = MusicUi.IconButton("\uE8BB", Loc.T("Player.Close"), Close);
        DockPanel.SetDock(close, Dock.Right);
        bar.Children.Add(close);
        var back = MusicUi.IconButton("\uE72B", Loc.T("Nav.Back"), Close);
        back.Margin = new Thickness(8, 0, 4, 0);
        DockPanel.SetDock(back, Dock.Left);
        bar.Children.Add(back);
        DockPanel.SetDock(_tools, Dock.Right);
        bar.Children.Add(_tools);
        _title.Text = book.Name;
        bar.Children.Add(_title);
        SetDock(bar, Dock.Top);
        Children.Add(bar);

        var bottom = new DockPanel { Background = MusicUi.B("Bg1"), Height = 44 };
        DockPanel.SetDock(_where, Dock.Right);
        bottom.Children.Add(_where);
        bottom.Children.Add(_slider);
        SetDock(bottom, Dock.Bottom);
        Children.Add(bottom);
        Children.Add(_stage);

        _slider.ValueChanged += (_, _) => { if (!_sliderBusy) OnSlider(); };
        _save.Tick += (_, _) => { _save.Stop(); SaveProgress(); };
        _stage.MouseLeftButtonUp += (_, e) =>
        {
            if (_pages == null || e.OriginalSource is ScrollBar) return;
            var x = e.GetPosition(_stage).X / Math.Max(1, _stage.ActualWidth);
            if (x < 0.3) Turn(-1);
            else if (x > 0.7) Turn(1);
        };
        _stage.MouseWheel += (_, e) =>
        {
            if (_pages == null) return;
            if (_fitWidth && _scroll.ScrollableHeight > 0)
            {
                if (e.Delta < 0 && _scroll.VerticalOffset < _scroll.ScrollableHeight - 1) return;
                if (e.Delta > 0 && _scroll.VerticalOffset > 1) return;
            }
            Turn(e.Delta < 0 ? 1 : -1, forward: true);
            e.Handled = true;
        };
        Unloaded += (_, _) => Shutdown();
        _stage.Children.Add(new TextBlock { Text = Loc.T("Common.Loading"), Foreground = Brushes.Gray, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        if (start) _ = StartAsync();
    }

    // ------------------------------------------------------------ loading

    private async Task StartAsync()
    {
        try
        {
            var file = await FetchAsync();
            var ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext is not (".epub" or ".pdf" or ".cbz" or ".cbr" or ".cb7" or ".cbt" or ".zip" or ".rar" or ".7z"))
                ext = Sniff(file) ?? ext; // the server did not say the type (e.g. PDFs have no container): look at the file itself
            var start = _fromStart ? 0 : SavedPosition(_book);
            switch (ext)
            {
                case ".epub":
                    Kind = "epub";
                    await OpenEpubAsync(file, (int)(start / 1000), start % 1000 / 1000.0);
                    break;
                case ".pdf":
                    Kind = "pdf";
                    OpenPaged(await PdfPages.OpenAsync(file), (int)start);
                    break;
                case ".cbz" or ".cbr" or ".cb7" or ".cbt" or ".zip" or ".rar" or ".7z":
                    Kind = "comic";
                    OpenPaged(ArchivePages.Open(file), (int)start);
                    break;
                default:
                    throw new NotSupportedException(string.Format(Loc.T("Book.Unsupported"), FormatName(_book)));
            }
            Ready = true;
        }
        catch (Exception ex)
        {
            Log.Warn("book reader: " + ex.Message);
            Error = ex.Message;
            _stage.Children.Clear();
            _stage.Children.Add(new TextBlock { Text = ex.Message, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap, MaxWidth = 600, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        }
    }

    /// <summary>The book file: from the downloads, else into the cache (kept for the next time).</summary>
    private async Task<string> FetchAsync()
    {
        if (OfflineStore.Playable(_book.Id) is { } dl) return dl.FilePath;
        var ext = Ext(_book);
        var dir = Paths.Ensure(Path.Combine(Paths.Cache, "books"));
        var path = Path.Combine(dir, _book.Id + ext);
        if (File.Exists(path) && new FileInfo(path).Length > 0) return path;
        var api = AppState.Api ?? throw new InvalidOperationException(Loc.T("Book.NeedDownload"));
        if (!AppState.IsOnline) throw new InvalidOperationException(Loc.T("Book.NeedDownload"));
        var tmp = path + ".part";
        await using (var src = await api.OpenStreamAsync(api.DownloadPath(_book.Id), 0, CancellationToken.None))
        await using (var dst = File.Create(tmp))
            await src.CopyToAsync(dst);
        File.Move(tmp, path, true);
        return path;
    }

    /// <summary>Guesses a book's type from the first bytes of the file: PDF, EPUB (zip with an epub mimetype), comic archives.</summary>
    internal static string? Sniff(string file)
    {
        try
        {
            var head = new byte[64];
            int n;
            using (var fs = File.OpenRead(file)) n = fs.Read(head, 0, head.Length);
            if (n >= 5 && head[0] == '%' && head[1] == 'P' && head[2] == 'D' && head[3] == 'F' && head[4] == '-') return ".pdf";
            if (n >= 4 && head[0] == 'P' && head[1] == 'K' && head[2] == 3 && head[3] == 4)
            {
                using var zip = System.IO.Compression.ZipFile.OpenRead(file);
                var mime = zip.GetEntry("mimetype");
                if (mime != null)
                {
                    using var r = new StreamReader(mime.Open());
                    if (r.ReadToEnd().Trim() == "application/epub+zip") return ".epub";
                }
                return zip.GetEntry("META-INF/container.xml") != null ? ".epub" : ".cbz";
            }
            if (n >= 4 && head[0] == 'R' && head[1] == 'a' && head[2] == 'r' && head[3] == '!') return ".cbr";
            if (n >= 6 && head[0] == '7' && head[1] == 'z' && head[2] == 0xBC && head[3] == 0xAF && head[4] == 0x27 && head[5] == 0x1C) return ".cb7";
        }
        catch (Exception ex) { Log.Warn("book type: " + ex.Message); }
        return null;
    }

    // ------------------------------------------------------------ paged (PDF, comics)

    private void OpenPaged(IPageSource src, int start)
    {
        _pages = src;
        if (src.Count == 0) throw new InvalidDataException(Loc.T("Book.Empty"));
        _fitWidth = false;
        var pair = new Grid();
        pair.ColumnDefinitions.Add(new ColumnDefinition());
        pair.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_right, 1);
        pair.Children.Add(_left);
        pair.Children.Add(_right);
        _scroll.Content = pair;
        _stage.Children.Clear();
        _stage.Children.Add(_scroll);
        _slider.Maximum = Math.Max(0, src.Count - 1);
        _slider.SmallChange = _slider.LargeChange = 1;
        _slider.IsSnapToTickEnabled = true;
        _slider.TickFrequency = 1;
        _slider.FlowDirection = AppState.Prefs.ReaderRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        _tools.Children.Clear();
        Tool("\uE740", Loc.T("Player.Fullscreen"), () => (Application.Current.MainWindow as MainWindow)?.ToggleFullscreen());
        Tool("\uE9A6", Loc.T("Book.FitWidth"), () => { _fitWidth = !_fitWidth; Layout(); });
        Tool("\uE8A9", Loc.T("Book.TwoPages"), () => { AppState.Prefs.ReaderTwoPages = !AppState.Prefs.ReaderTwoPages; AppState.SavePrefs(); _ = ShowPageAsync(); });
        Tool("\uE8AB", Loc.T("Book.RightToLeft"), () =>
        {
            AppState.Prefs.ReaderRightToLeft = !AppState.Prefs.ReaderRightToLeft;
            AppState.SavePrefs();
            _slider.FlowDirection = AppState.Prefs.ReaderRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            _ = ShowPageAsync();
        });
        _page = Math.Clamp(start, 0, src.Count - 1);
        SizeChanged += (_, _) => Layout();
        _ = ShowPageAsync();
    }

    private void Tool(string glyph, string tip, Action a) => _tools.Children.Add(MusicUi.IconButton(glyph, tip, a));

    private bool TwoUp => AppState.Prefs.ReaderTwoPages && !_fitWidth && _page > 0 && _pages != null && _page < _pages.Count - 1;

    private async Task ShowPageAsync()
    {
        if (_pages == null) return;
        var w = (int)Math.Max(800, _stage.ActualWidth * VisualTreeHelper.GetDpi(this).DpiScaleX);
        var two = TwoUp;
        var a = await _pages.RenderAsync(_page, two ? w / 2 : w);
        BitmapSource? b = two ? await _pages.RenderAsync(_page + 1, w / 2) : null;
        if (_closed) return;
        var rtl = AppState.Prefs.ReaderRightToLeft;
        _left.Source = two && rtl ? b : a;
        _right.Source = two ? (rtl ? a : b) : null;
        _right.Visibility = two ? Visibility.Visible : Visibility.Collapsed;
        Layout();
        _scroll.ScrollToTop();
        Position = _page;
        _sliderBusy = true;
        _slider.Value = _page;
        _sliderBusy = false;
        _where.Text = two ? $"{_page + 1}–{_page + 2} / {_pages.Count}" : $"{_page + 1} / {_pages.Count}";
        Remember();
        // render the next pages in the background
        _ = _pages.RenderAsync(Math.Min(_pages.Count - 1, _page + (two ? 2 : 1)), two ? w / 2 : w);
    }

    private new void Layout()
    {
        var h = Math.Max(100, _stage.ActualHeight);
        var w = Math.Max(100, _stage.ActualWidth);
        var two = _right.Visibility == Visibility.Visible;
        foreach (var img in new[] { _left, _right })
        {
            if (_fitWidth)
            {
                img.Width = w - 20;
                img.Height = double.NaN;
            }
            else
            {
                img.Height = h;
                img.Width = two ? w / 2 : w;
            }
        }
        _left.HorizontalAlignment = two ? HorizontalAlignment.Right : HorizontalAlignment.Center;
        _right.HorizontalAlignment = HorizontalAlignment.Left;
        _scroll.VerticalScrollBarVisibility = _fitWidth ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
    }

    /// <summary>Next/previous page; in right-to-left mode the arrow keys are mirrored.</summary>
    public void Turn(int dir, bool forward = false)
    {
        if (_pages == null)
        {
            _ = EpubTurnAsync(dir);
            return;
        }
        if (!forward && AppState.Prefs.ReaderRightToLeft) dir = -dir;
        var step = TwoUp || (AppState.Prefs.ReaderTwoPages && dir < 0 && _page > 2) ? 2 : 1;
        var n = Math.Clamp(_page + dir * step, 0, _pages.Count - 1);
        if (n == _page) return;
        _page = n;
        _ = ShowPageAsync();
    }

    public void GoToPage(int page)
    {
        if (_pages == null) return;
        _page = Math.Clamp(page, 0, _pages.Count - 1);
        _ = ShowPageAsync();
    }

    private void OnSlider()
    {
        if (_pages != null) GoToPage((int)Math.Round(_slider.Value));
        else if (_epub != null) _ = GoToChapterAsync((int)Math.Round(_slider.Value), 0);
    }

    // ------------------------------------------------------------ EPUB

    private async Task OpenEpubAsync(string file, int chapter, double fraction)
    {
        var dir = Path.Combine(Paths.Cache, "books", _book.Id + "_epub");
        var stamp = Path.Combine(dir, ".source");
        var src = $"{file}|{new FileInfo(file).Length}";
        if (!File.Exists(stamp) || File.ReadAllText(stamp) != src)
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            await Task.Run(() => ZipFile.ExtractToDirectory(file, dir, true));
            File.WriteAllText(stamp, src);
        }
        _epub = Epub.Load(dir);
        _web = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.Black };
        _stage.Children.Clear();
        _stage.Children.Add(_web);
        var env = await CoreWebView2Environment.CreateAsync(null, Paths.Ensure(Path.Combine(Paths.Cache, "webview")));
        await _web.EnsureCoreWebView2Async(env);
        var core = _web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.SetVirtualHostNameToFolderMapping("book.flimmer", dir, CoreWebView2HostResourceAccessKind.Deny);
        // links to the outside open in the normal browser, never inside the book
        core.NewWindowRequested += (_, e) => { e.Handled = true; };
        core.NavigationStarting += (_, e) =>
        {
            if (!e.Uri.StartsWith("https://book.flimmer/", StringComparison.OrdinalIgnoreCase)) { e.Cancel = true; return; }
            var rel = Uri.UnescapeDataString(new Uri(e.Uri).AbsolutePath.TrimStart('/'));
            var idx = _epub.IndexOf(rel);
            if (idx >= 0 && idx != _chapter) { _chapter = idx; _chapterFraction = 0; }
        };
        core.NavigationCompleted += async (_, _) => await OnChapterLoadedAsync();
        core.WebMessageReceived += (_, e) =>
        {
            try
            {
                using var doc = JsonDocument.Parse(e.WebMessageAsJson);
                var r = doc.RootElement;
                switch (r.GetProperty("t").GetString())
                {
                    case "pos": _chapterFraction = r.GetProperty("f").GetDouble(); Remember(); break;
                    case "key": OnKey(r.GetProperty("k").GetString() ?? ""); break;
                }
            }
            catch (Exception ex) { Log.Warn("epub msg: " + ex.Message); }
        };
        _slider.Maximum = Math.Max(0, _epub.Spine.Count - 1);
        _slider.IsSnapToTickEnabled = true;
        _slider.TickFrequency = 1;
        _tools.Children.Clear();
        Tool("\uE8FD", Loc.T("Book.Contents"), ShowContents);
        Tool("\uE8E7", Loc.T("Book.Smaller"), () => SetFont(-1));
        Tool("\uE8E8", Loc.T("Book.Bigger"), () => SetFont(+1));
        Tool("\uE793", Loc.T("Book.Theme"), () =>
        {
            AppState.Prefs.ReaderTheme = AppState.Prefs.ReaderTheme switch { "dark" => "sepia", "sepia" => "light", _ => "dark" };
            AppState.SavePrefs();
            _ = ApplyStyleAsync();
        });
        Tool("\uE740", Loc.T("Player.Fullscreen"), () => (Application.Current.MainWindow as MainWindow)?.ToggleFullscreen());
        await GoToChapterAsync(Math.Clamp(chapter, 0, _epub.Spine.Count - 1), fraction);
    }

    private async Task GoToChapterAsync(int chapter, double fraction, string? anchor = null)
    {
        if (_epub == null || _web?.CoreWebView2 == null) return;
        _chapter = Math.Clamp(chapter, 0, _epub.Spine.Count - 1);
        _chapterFraction = fraction;
        var url = "https://book.flimmer/" + string.Join('/', _epub.Spine[_chapter].Split('/').Select(Uri.EscapeDataString)) + (anchor != null ? "#" + anchor : "");
        _web.CoreWebView2.Navigate(url);
        await Task.CompletedTask;
    }

    private async Task OnChapterLoadedAsync()
    {
        await ApplyStyleAsync();
        await _web!.CoreWebView2.ExecuteScriptAsync(EpubScript.Replace("__F__", _chapterFraction.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        _sliderBusy = true;
        _slider.Value = _chapter;
        _sliderBusy = false;
        Remember();
        _web.Focus();
    }

    private const string EpubScript = """
        (function(){
          const se = document.scrollingElement || document.documentElement;
          const max = () => Math.max(1, se.scrollHeight - innerHeight);
          requestAnimationFrame(() => { se.scrollTop = __F__ * max(); send(); });
          let t; function send(){ chrome.webview.postMessage({t:'pos', f: se.scrollTop / max()}); }
          addEventListener('scroll', () => { clearTimeout(t); t = setTimeout(send, 250); });
          addEventListener('keydown', e => {
            const k = e.key;
            if (['ArrowRight','ArrowLeft','PageDown','PageUp',' ','Escape','Home','End','f','F11'].includes(k)) {
              if ((k === 'PageDown' || k === ' ' || k === 'ArrowRight') && se.scrollTop < max() - 2) return;
              if ((k === 'PageUp' || k === 'ArrowLeft') && se.scrollTop > 2) return;
              e.preventDefault(); chrome.webview.postMessage({t:'key', k: k});
            }
          });
          window.flimmerAtEnd = () => se.scrollTop >= max() - 2;
          window.flimmerAtStart = () => se.scrollTop <= 2;
          window.flimmerPage = d => se.scrollBy({top: d * (innerHeight - 60), behavior: 'smooth'});
        })();
        """;

    private async Task ApplyStyleAsync()
    {
        if (_web?.CoreWebView2 == null) return;
        var (bg, fg, link) = AppState.Prefs.ReaderTheme switch
        {
            "light" => ("#fafafa", "#1d1d1f", "#6b3fd0"),
            "sepia" => ("#f4ecd8", "#3b2f1e", "#7a4b12"),
            _ => ("#121218", "#dcdce4", "#b892ff"),
        };
        _web.DefaultBackgroundColor = System.Drawing.ColorTranslator.FromHtml(bg);
        var css = $"html{{background:{bg}!important}} body{{background:{bg}!important;color:{fg}!important;font-size:{AppState.Prefs.ReaderFontSize}px!important;" +
                  "line-height:1.65!important;max-width:44em;margin:0 auto!important;padding:48px 32px 30vh!important;font-family:Georgia,'Segoe UI',serif}" +
                  $"a{{color:{link}!important}} img,svg{{max-width:100%!important;height:auto!important}} p,div,span,li{{color:inherit!important;background:transparent!important}}";
        await _web.CoreWebView2.ExecuteScriptAsync(
            $"(function(){{let s=document.getElementById('flimmer-style'); if(!s){{s=document.createElement('style'); s.id='flimmer-style'; document.head.appendChild(s);}} s.textContent={JsonSerializer.Serialize(css)};}})();");
    }

    private void SetFont(int delta)
    {
        AppState.Prefs.ReaderFontSize = Math.Clamp(AppState.Prefs.ReaderFontSize + delta * 2, 12, 40);
        AppState.SavePrefs();
        _ = ApplyStyleAsync();
    }

    private async Task EpubTurnAsync(int dir)
    {
        if (_web?.CoreWebView2 == null || _epub == null) return;
        var edge = await _web.CoreWebView2.ExecuteScriptAsync(dir > 0 ? "window.flimmerAtEnd && flimmerAtEnd()" : "window.flimmerAtStart && flimmerAtStart()");
        if (edge == "true")
        {
            var n = _chapter + dir;
            if (n >= 0 && n < _epub.Spine.Count) await GoToChapterAsync(n, dir > 0 ? 0 : 1);
            else if (dir > 0) { Position = _chapter * 1000 + 1000; SaveProgress(finished: true); }
        }
        else await _web.CoreWebView2.ExecuteScriptAsync($"flimmerPage({dir})");
    }

    private void ShowContents()
    {
        if (_epub == null) return;
        var menu = new ContextMenu { MaxHeight = 520 };
        foreach (var (title, href) in _epub.Toc.Count > 0 ? _epub.Toc : _epub.Spine.Select((s, i) => (string.Format(Loc.T("Book.Chapter"), i + 1), s)).ToList())
        {
            var mi = new MenuItem { Header = title };
            var parts = href.Split('#');
            mi.Click += (_, _) =>
            {
                var idx = _epub.IndexOf(parts[0]);
                if (idx >= 0) _ = GoToChapterAsync(idx, 0, parts.Length > 1 ? parts[1] : null);
            };
            mi.IsChecked = _epub.IndexOf(parts[0]) == _chapter;
            menu.Items.Add(mi);
        }
        menu.PlacementTarget = _tools;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    public async Task<bool> CaptureAsync(string path)
    {
        if (_web?.CoreWebView2 == null) return false;
        await using var fs = File.Create(path);
        await _web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs);
        return true;
    }

    // ------------------------------------------------------------ progress

    private void Remember()
    {
        if (_epub != null)
        {
            Position = _chapter * 1000 + (long)Math.Clamp(_chapterFraction * 999, 0, 999);
            _where.Text = $"{string.Format(Loc.T("Book.Chapter"), _chapter + 1)} / {_epub.Spine.Count} · {_chapterFraction * 100:0} %";
        }
        _save.Stop();
        _save.Start();
    }

    private bool IsAtEnd => _pages != null ? _page >= _pages.Count - (TwoUp ? 2 : 1) : _epub != null && _chapter == _epub.Spine.Count - 1 && _chapterFraction > 0.98;

    private void SaveProgress(bool finished = false)
    {
        if (!Ready && !finished) return;
        _ = SaveProgressAsync(_book, Position, finished || IsAtEnd);
    }

    /// <summary>Stores the reading position on the server; offline (or on errors) locally, the sync sends it later.</summary>
    public static async Task SaveProgressAsync(BaseItem book, long position, bool done)
    {
        var ticks = position * TimeSpan.TicksPerSecond;
        book.UserData ??= new UserItemData();
        book.UserData.PlaybackPositionTicks = done ? 0 : ticks;
        book.UserData.Played = done || book.UserData.Played;
        var played = book.UserData.Played;
        var api = AppState.Api;
        if (api != null && AppState.IsOnline)
        {
            OfflineStore.RecordProgress(book.Id, ticks, played, dirty: false);
            try { await api.UpdateUserDataAsync(book.Id, played ? 0 : ticks, played, DateTime.UtcNow); }
            catch (Exception ex)
            {
                Log.Warn("book progress: " + ex.Message);
                OfflineStore.RecordProgress(book.Id, ticks, played, dirty: true);
            }
        }
        else OfflineStore.RecordProgress(book.Id, ticks, played, dirty: true);
    }

    /// <summary>For tests: number of pages and width of the first rendered page of a PDF or comic file.</summary>
    public static async Task<(int pages, int width)> ProbePagesAsync(string file)
    {
        using IPageSource src = Path.GetExtension(file).ToLowerInvariant() == ".pdf" ? await PdfPages.OpenAsync(file) : ArchivePages.Open(file);
        var first = await src.RenderAsync(0, 800);
        return (src.Count, first?.PixelWidth ?? 0);
    }

    /// <summary>For tests: fetches the book file like the reader does (download or cache).</summary>
    public static Task<string> FetchForTestAsync(BaseItem book) => new BookReader(book, false, start: false).FetchAsync();

    // ------------------------------------------------------------ keys and closing

    public void OnKey(KeyEventArgs e)
    {
        var k = e.Key switch
        {
            Key.Right => "ArrowRight", Key.Left => "ArrowLeft", Key.PageDown or Key.Down => "PageDown", Key.PageUp or Key.Up => "PageUp",
            Key.Space => " ", Key.Escape => "Escape", Key.Home => "Home", Key.End => "End", Key.F => "f", Key.F11 => "F11", _ => "",
        };
        if (k == "") return;
        // inside the EPUB the page handles scrolling first and sends the rest back
        if (_web != null && _web.IsKeyboardFocusWithin && k is not "Escape" and not "F11" and not "f") return;
        OnKey(k);
        e.Handled = true;
    }

    private void OnKey(string k)
    {
        switch (k)
        {
            case "ArrowRight": Turn(1); break;
            case "ArrowLeft": Turn(-1); break;
            case "PageDown" or " ": Turn(1, forward: true); break;
            case "PageUp": Turn(-1, forward: true); break;
            case "Home": if (_pages != null) GoToPage(0); else _ = GoToChapterAsync(0, 0); break;
            case "End": if (_pages != null) GoToPage(_pages.Count - 1); else if (_epub != null) _ = GoToChapterAsync(_epub.Spine.Count - 1, 0); break;
            case "f" or "F11": (Application.Current.MainWindow as MainWindow)?.ToggleFullscreen(); break;
            case "Escape":
                if (Application.Current.MainWindow is MainWindow { IsFullscreen: true } mw) mw.SetFullscreen(false);
                else Close();
                break;
        }
    }

    private void Shutdown()
    {
        if (_closed) return;
        _closed = true;
        _save.Stop();
        SaveProgress();
        _pages?.Dispose();
        _web?.Dispose();
        if (Current == this) Current = null;
    }

    public void Close()
    {
        Shutdown();
        if (Application.Current.MainWindow is MainWindow mw)
        {
            if (mw.IsFullscreen) mw.SetFullscreen(false);
            mw.HidePlayer(this);
        }
    }

    // ------------------------------------------------------------ page sources

    private interface IPageSource : IDisposable
    {
        int Count { get; }
        Task<BitmapSource?> RenderAsync(int index, int width);
    }

    /// <summary>PDF pages rendered by Windows (Windows.Data.Pdf), cached per page and width.</summary>
    private sealed class PdfPages : IPageSource
    {
        // The file is read into memory and handed over as a stream (no StorageFile broker):
        // WinRT objects left for the finalizer at app exit made the process end with 0xC0000409.
        private Windows.Data.Pdf.PdfDocument? _doc;
        private Windows.Storage.Streams.InMemoryRandomAccessStream? _src;
        private readonly Dictionary<(int, int), BitmapSource> _cache = new();
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly int _count;
        private PdfPages(Windows.Data.Pdf.PdfDocument doc, Windows.Storage.Streams.InMemoryRandomAccessStream src)
        {
            _doc = doc;
            _src = src;
            _count = (int)doc.PageCount;
        }
        public int Count => _count;

        // all WinRT work runs on thread-pool (MTA) threads, never on the WPF thread
        public static Task<PdfPages> OpenAsync(string file) => Task.Run(() => OpenCoreAsync(file));

        private static async Task<PdfPages> OpenCoreAsync(string file)
        {
            var bytes = await File.ReadAllBytesAsync(file);
            var src = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            using (var w = new Windows.Storage.Streams.DataWriter(src.GetOutputStreamAt(0)))
            {
                w.WriteBytes(bytes);
                await w.StoreAsync();
                await w.FlushAsync();
                w.DetachStream();
            }
            src.Seek(0);
            return new PdfPages(await Windows.Data.Pdf.PdfDocument.LoadFromStreamAsync(src), src);
        }

        public Task<BitmapSource?> RenderAsync(int index, int width) => Task.Run(() => RenderCoreAsync(index, width));

        private async Task<BitmapSource?> RenderCoreAsync(int index, int width)
        {
            if (index < 0 || index >= Count || _doc == null) return null;
            width = Math.Clamp(width / 200 * 200 + 200, 400, 4000);
            await _gate.WaitAsync(); // the cache is only touched inside the gate (several threads)
            try
            {
                if (_cache.TryGetValue((index, width), out var hit)) return hit;
                using var page = _doc.GetPage((uint)index);
                using var ras = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                await page.RenderToStreamAsync(ras, new Windows.Data.Pdf.PdfPageRenderOptions { DestinationWidth = (uint)width, BackgroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255) });
                var ms = new MemoryStream();
                using (var rs = ras.AsStreamForRead()) await rs.CopyToAsync(ms);
                ms.Position = 0;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                if (_cache.Count > 12) _cache.Clear();
                _cache[(index, width)] = bmp;
                return bmp;
            }
            finally { _gate.Release(); }
        }

        public void Dispose()
        {
            _gate.Wait();
            _cache.Clear();
            _gate.Release();
            _doc = null;
            _src?.Dispose();
            _src = null;
            // release the WinRT wrappers now, while the app is alive (not in the finalizer at exit)
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }

    /// <summary>Comic pages from a ZIP/RAR/7z/TAR archive (SharpCompress), in natural name order.</summary>
    private sealed class ArchivePages : IPageSource
    {
        private readonly SharpCompress.Archives.IArchive _archive;
        private readonly List<SharpCompress.Archives.IArchiveEntry> _entries;
        private readonly Dictionary<int, BitmapSource> _cache = new();
        private readonly object _lock = new();

        private ArchivePages(SharpCompress.Archives.IArchive archive)
        {
            _archive = archive;
            _entries = archive.Entries
                .Where(e => !e.IsDirectory && e.Key != null && ImageExt.Contains(Path.GetExtension(e.Key).ToLowerInvariant()) && !Path.GetFileName(e.Key).StartsWith('.'))
                .OrderBy(e => e.Key!, NaturalComparer.Instance)
                .ToList();
        }

        public static ArchivePages Open(string file) => new(SharpCompress.Archives.ArchiveFactory.OpenArchive(file));
        public int Count => _entries.Count;

        public Task<BitmapSource?> RenderAsync(int index, int width)
        {
            if (index < 0 || index >= Count) return Task.FromResult<BitmapSource?>(null);
            lock (_lock) if (_cache.TryGetValue(index, out var hit)) return Task.FromResult<BitmapSource?>(hit);
            return Task.Run<BitmapSource?>(() =>
            {
                var ms = new MemoryStream();
                lock (_lock)
                {
                    if (_cache.TryGetValue(index, out var hit2)) return hit2;
                    using var s = _entries[index].OpenEntryStream();
                    s.CopyTo(ms);
                }
                ms.Position = 0;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = Math.Clamp(width, 400, 3000);
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                lock (_lock)
                {
                    if (_cache.Count > 10) _cache.Clear();
                    _cache[index] = bmp;
                }
                return bmp;
            });
        }

        public void Dispose() => _archive.Dispose();
    }

    private sealed class NaturalComparer : IComparer<string>
    {
        public static readonly NaturalComparer Instance = new();
        [System.Runtime.InteropServices.DllImport("shlwapi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern int StrCmpLogicalW(string a, string b);
        public int Compare(string? x, string? y) => StrCmpLogicalW(x ?? "", y ?? "");
    }
}

/// <summary>The parts of an unpacked EPUB the reader needs: reading order (spine) and table of contents.</summary>
public sealed class Epub
{
    public List<string> Spine { get; } = new();
    public List<(string Title, string Href)> Toc { get; } = new();

    public int IndexOf(string relPath)
    {
        var p = relPath.Replace('\\', '/').Split('#')[0];
        return Spine.FindIndex(s => string.Equals(s, p, StringComparison.OrdinalIgnoreCase));
    }

    public static Epub Load(string dir)
    {
        var e = new Epub();
        var container = XDocument.Load(Path.Combine(dir, "META-INF", "container.xml"));
        var opfRel = container.Descendants().First(x => x.Name.LocalName == "rootfile").Attribute("full-path")!.Value;
        var opfDir = Path.GetDirectoryName(opfRel)?.Replace('\\', '/') ?? "";
        string Rel(string href) => Normalize(string.IsNullOrEmpty(opfDir) ? href : opfDir + "/" + href);
        var opf = XDocument.Load(Path.Combine(dir, opfRel));
        var manifest = opf.Descendants().Where(x => x.Name.LocalName == "item")
            .ToDictionary(x => x.Attribute("id")!.Value, x => (Href: Uri.UnescapeDataString(x.Attribute("href")!.Value), Props: x.Attribute("properties")?.Value ?? "", Type: x.Attribute("media-type")?.Value ?? ""));
        foreach (var r in opf.Descendants().Where(x => x.Name.LocalName == "itemref"))
            if (manifest.TryGetValue(r.Attribute("idref")!.Value, out var m) && r.Attribute("linear")?.Value != "no") e.Spine.Add(Rel(m.Href));
        // table of contents: EPUB 3 nav document, else EPUB 2 NCX
        try
        {
            var nav = manifest.Values.FirstOrDefault(m => m.Props.Split(' ').Contains("nav"));
            if (nav.Href != null)
            {
                var navRel = Rel(nav.Href);
                var navDir = Path.GetDirectoryName(navRel)?.Replace('\\', '/') ?? "";
                var doc = XDocument.Load(Path.Combine(dir, navRel));
                var toc = doc.Descendants().FirstOrDefault(x => x.Name.LocalName == "nav" && (string?)x.Attributes().FirstOrDefault(a => a.Name.LocalName == "type") == "toc")
                          ?? doc.Descendants().FirstOrDefault(x => x.Name.LocalName == "nav");
                foreach (var a in toc?.Descendants().Where(x => x.Name.LocalName == "a") ?? Enumerable.Empty<XElement>())
                    if (a.Attribute("href")?.Value is { } h) e.Toc.Add((a.Value.Trim(), Normalize(string.IsNullOrEmpty(navDir) ? h : navDir + "/" + h)));
            }
            else if (manifest.Values.FirstOrDefault(m => m.Type == "application/x-dtbncx+xml") is { Href: not null } ncx)
            {
                var ncxRel = Rel(ncx.Href);
                var ncxDir = Path.GetDirectoryName(ncxRel)?.Replace('\\', '/') ?? "";
                foreach (var p in XDocument.Load(Path.Combine(dir, ncxRel)).Descendants().Where(x => x.Name.LocalName == "navPoint"))
                {
                    var label = p.Descendants().FirstOrDefault(x => x.Name.LocalName == "text")?.Value.Trim() ?? "";
                    var src = p.Descendants().FirstOrDefault(x => x.Name.LocalName == "content")?.Attribute("src")?.Value;
                    if (src != null) e.Toc.Add((label, Normalize(string.IsNullOrEmpty(ncxDir) ? src : ncxDir + "/" + src)));
                }
            }
        }
        catch (Exception ex) { Log.Warn("epub toc: " + ex.Message); }
        if (e.Spine.Count == 0) throw new InvalidDataException(Loc.T("Book.Empty"));
        return e;
    }

    private static string Normalize(string path)
    {
        var anchor = "";
        var i = path.IndexOf('#');
        if (i >= 0) { anchor = path[i..]; path = path[..i]; }
        var stack = new List<string>();
        foreach (var part in Uri.UnescapeDataString(path).Replace('\\', '/').Split('/'))
        {
            if (part is "" or ".") continue;
            if (part == "..") { if (stack.Count > 0) stack.RemoveAt(stack.Count - 1); }
            else stack.Add(part);
        }
        return string.Join('/', stack) + anchor;
    }
}
