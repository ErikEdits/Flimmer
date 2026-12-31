using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Flimmer.Core;

/// <summary>
/// Test hook for UI checks without a visible window (only with FLIMMER_HOME set).
/// FLIMMER_OFFSCREEN=1 puts the window far outside the screen, without taskbar button and without taking focus.
/// FLIMMER_SCRIPT=file runs one step per line after start:
///   page:&lt;debug page&gt;   (same names as FLIMMER_DEBUG_PAGE)
///   wait:&lt;seconds&gt;
///   key:&lt;Key&gt;          (sent to the current page, e.g. key:Right)
///   snap:&lt;file.png&gt;    (renders the window into a PNG, relative to the script folder)
///   size:&lt;w&gt;x&lt;h&gt;
///   exit
/// </summary>
public static class UiScript
{
    public static bool Offscreen => Environment.GetEnvironmentVariable("FLIMMER_HOME") != null && Environment.GetEnvironmentVariable("FLIMMER_OFFSCREEN") == "1";

    public static void PrepareWindow(Window w)
    {
        if (!Offscreen) return;
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.WindowState = WindowState.Normal;
        w.Left = -30000;
        w.Top = -30000;
        w.ShowActivated = false;
        w.ShowInTaskbar = false;
    }

    public static async Task RunAsync(Window w, Func<string, Task> openPage)
    {
        var file = Environment.GetEnvironmentVariable("FLIMMER_SCRIPT");
        if (string.IsNullOrEmpty(file) || Environment.GetEnvironmentVariable("FLIMMER_HOME") == null || !File.Exists(file)) return;
        var dir = Path.GetDirectoryName(Path.GetFullPath(file))!;
        foreach (var raw in await File.ReadAllLinesAsync(file))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var i = line.IndexOf(':');
            var cmd = i < 0 ? line : line[..i];
            var arg = i < 0 ? "" : line[(i + 1)..];
            try
            {
                switch (cmd)
                {
                    case "page": await openPage(arg); break;
                    case "wait": await Task.Delay(TimeSpan.FromSeconds(double.Parse(arg, System.Globalization.CultureInfo.InvariantCulture))); break;
                    case "size":
                        var p = arg.Split('x');
                        w.Width = double.Parse(p[0]);
                        w.Height = double.Parse(p[1]);
                        break;
                    case "key": SendKey(w, Enum.Parse<Key>(arg)); break;
                    case "snap": Snap(w, Path.Combine(dir, arg)); break;
                    case "snapweb": // the web part of the book reader (WebView2 is not in the WPF snapshot)
                        if (Flimmer.Views.BookReader.Current is { } br) await br.CaptureAsync(Path.Combine(dir, arg));
                        else if (Flimmer.Views.TrailerView.Current is { } tv) await tv.CaptureAsync(Path.Combine(dir, arg));
                        break;
                    case "trailerstate": // logs what the trailer browser shows
                        if (Flimmer.Views.TrailerView.Current is { } ts) Log.Info("trailer state: " + await ts.StateAsync());
                        else Log.Info("trailer state: none");
                        break;
                    case "scrollto": // scrollto:<px> – scrolls the current page
                        if (MainScroll() is { } sv0) { sv0.ScrollToVerticalOffset(double.Parse(arg, System.Globalization.CultureInfo.InvariantCulture)); sv0.UpdateLayout(); }
                        break;
                    case "scrollsnap": // scrollsnap:<to px>:<frames>:<prefix> – smooth scroll with one snapshot per frame (eased)
                    {
                        var a = arg.Split(':', 3);
                        if (MainScroll() is not { } sv) break;
                        var from = sv.VerticalOffset;
                        var to = Math.Min(double.Parse(a[0], System.Globalization.CultureInfo.InvariantCulture), sv.ScrollableHeight);
                        var n = int.Parse(a[1]);
                        for (var k = 0; k < n; k++)
                        {
                            var t = n == 1 ? 1 : k / (double)(n - 1);
                            var e = t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
                            sv.ScrollToVerticalOffset(from + (to - from) * e);
                            sv.UpdateLayout();
                            await Task.Delay(40);
                            Snap(w, Path.Combine(dir, $"{a[2]}{k:000}.png"));
                        }
                        break;
                    }
                    case "seek": // seek:<seconds>
                        Flimmer.Player.PlayerLauncher.Current?.RemotePlaystate("Seek", (long)(double.Parse(arg, System.Globalization.CultureInfo.InvariantCulture) * TimeSpan.TicksPerSecond));
                        break;
                    case "pause": Flimmer.Player.PlayerLauncher.Current?.RemotePlaystate("PlayPause", null); break;
                    case "controls": Flimmer.Player.PlayerLauncher.Current?.ScriptShowControls(); break;
                    case "overlay": Flimmer.Player.PlayerLauncher.Current?.ScriptOverlay(arg != "off"); break; // overlay:off|on
                    case "stats": Flimmer.Player.PlayerLauncher.Current?.ScriptStats(); break;
                    case "frame": // frame:<file.png> – the decoded video frame only (its time goes into the log)
                        Log.Info($"frame {arg} at {Flimmer.Player.PlayerLauncher.Current?.ScriptPos():0.000} s");
                        Flimmer.Player.PlayerLauncher.Current?.CaptureFrame(Path.Combine(dir, arg));
                        break;
                    case "clip": // clip:<seconds>:<file.mkv> – the next seconds of the playing video from the buffer
                    {
                        var parts = arg.Split(':', 2);
                        Flimmer.Player.PlayerLauncher.Current?.DumpClip(double.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture), Path.Combine(dir, parts[1]));
                        break;
                    }
                    case "snapctl": SnapOwned(w, Path.Combine(dir, arg)); break;
                    case "streamhash": // reads the playing video once more through Flimmer's parallel loader and logs its SHA-256
                        if (Flimmer.Player.PlayerLauncher.Current?.ScriptUrl() is { } su)
                        {
                            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromMinutes(10) };
                            var started = DateTime.UtcNow;
                            var bytes = await http.GetByteArrayAsync(su);
                            Log.Info($"streamhash: {bytes.Length} bytes, sha256 {Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant()}, " +
                                     $"{(DateTime.UtcNow - started).TotalSeconds:0.0} s, parallel {StreamBooster.IsWrapped(su)}");
                        }
                        break;
                    case "pageinfo": // logs the shown page (home: its rows) and whether the offline banner shows
                        var content = Nav.Frame?.Content;
                        var banner = (w as MainWindow)?.OfflineBanner.Visibility == Visibility.Visible;
                        Log.Info($"pageinfo: online {AppState.IsOnline}, banner {banner}, visible {w.IsVisible}, "
                            + (content is Views.HomePage hp ? "home: " + hp.ScriptDescribe() : content?.GetType().Name ?? "none"));
                        break;
                    case "exit": App.Quit(); return;
                }
                Log.Info($"script: {line}");
            }
            catch (Exception ex) { Log.Warn($"script '{line}': {ex.Message}"); }
            await Task.Delay(150);
        }
    }

    /// <summary>The biggest scrolling area of the current page.</summary>
    private static System.Windows.Controls.ScrollViewer? MainScroll()
    {
        if (Nav.Frame?.Content is not DependencyObject page) return null;
        System.Windows.Controls.ScrollViewer? best = null;
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(page);
        while (queue.Count > 0)
        {
            var d = queue.Dequeue();
            if (d is System.Windows.Controls.ScrollViewer sv && sv.ScrollableHeight > (best?.ScrollableHeight ?? 0)) best = sv;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) queue.Enqueue(VisualTreeHelper.GetChild(d, i));
        }
        return best;
    }

    private static void SendKey(Window w, Key key)
    {
        var target = (IInputElement?)Keyboard.FocusedElement ?? w;
        var src = PresentationSource.FromVisual(w);
        if (src == null) return;
        var down = new KeyEventArgs(Keyboard.PrimaryDevice, src, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        target.RaiseEvent(down);
        if (down.Handled) return;
        target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, src, 0, key) { RoutedEvent = Keyboard.KeyDownEvent });
    }

    /// <summary>FLIMMER_SNAP_SCALE (e.g. 1.7) renders snapshots larger than the screen: sharp text for video recordings.</summary>
    private static RenderTargetBitmap NewBitmap(FrameworkElement root, DpiScale dpi)
    {
        var extra = double.TryParse(Environment.GetEnvironmentVariable("FLIMMER_SNAP_SCALE"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f) && f > 0 ? f / dpi.DpiScaleX : 1;
        return new RenderTargetBitmap((int)Math.Round(root.ActualWidth * dpi.DpiScaleX * extra), (int)Math.Round(root.ActualHeight * dpi.DpiScaleY * extra),
            dpi.PixelsPerInchX * extra, dpi.PixelsPerInchY * extra, PixelFormats.Pbgra32);
    }

    /// <summary>Only the windows over the main window (player controls), on a transparent background.</summary>
    public static void SnapOwned(Window w, string path)
    {
        if (w.Content is not FrameworkElement root) return;
        var dpi = VisualTreeHelper.GetDpi(w);
        var bmp = NewBitmap(root, dpi);
        foreach (Window o in w.OwnedWindows)
        {
            if (!o.IsVisible || o.Content is not FrameworkElement oroot || oroot.ActualWidth < 1) continue;
            var off = oroot.PointToScreen(new Point(0, 0)) - root.PointToScreen(new Point(0, 0));
            var v = new DrawingVisual();
            using (var dc = v.RenderOpen())
                dc.DrawRectangle(new VisualBrush(oroot), null, new Rect(off.X / dpi.DpiScaleX, off.Y / dpi.DpiScaleY, oroot.ActualWidth, oroot.ActualHeight));
            bmp.Render(v);
        }
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    public static void Snap(Window w, string path)
    {
        if (w.Content is not FrameworkElement root) return;
        root.UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(w);
        var bmp = NewBitmap(root, dpi);
        var bg = new DrawingVisual();
        using (var dc = bg.RenderOpen())
            dc.DrawRectangle(w.Background ?? Brushes.Black, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        bmp.Render(bg);
        bmp.Render(root);
        // the video itself is drawn by mpv in its own native window: its current frame is put in
        if (Flimmer.Player.PlayerLauncher.Current is { } pv && pv.IsLoaded)
        {
            var frame = Path.Combine(Path.GetTempPath(), $"flimmer-frame-{Environment.ProcessId}.png");
            try
            {
                if (File.Exists(frame)) File.Delete(frame);
                if (pv.CaptureFrame(frame))
                {
                    var img = new BitmapImage();
                    img.BeginInit();
                    img.CacheOption = BitmapCacheOption.OnLoad;
                    img.UriSource = new Uri(frame);
                    img.EndInit();
                    var r = pv.VideoRect(root);
                    // keep the aspect ratio inside the video area (black bars like mpv)
                    var scale = Math.Min(r.Width / img.PixelWidth, r.Height / img.PixelHeight);
                    var fw = img.PixelWidth * scale; var fh = img.PixelHeight * scale;
                    var v = new DrawingVisual();
                    using (var dc = v.RenderOpen())
                    {
                        dc.DrawRectangle(Brushes.Black, null, r);
                        dc.DrawImage(img, new Rect(r.X + (r.Width - fw) / 2, r.Y + (r.Height - fh) / 2, fw, fh));
                    }
                    bmp.Render(v);
                }
            }
            catch (Exception ex) { Log.Warn("snap video frame: " + ex.Message); }
            finally { try { File.Delete(frame); } catch { } }
        }
        // windows on top of the main window (player controls sit in their own window over the video)
        foreach (Window o in w.OwnedWindows)
        {
            if (!o.IsVisible || o.Content is not FrameworkElement oroot || oroot.ActualWidth < 1) continue;
            try
            {
                var off = oroot.PointToScreen(new Point(0, 0)) - root.PointToScreen(new Point(0, 0));
                var v = new DrawingVisual();
                using (var dc = v.RenderOpen())
                    dc.DrawRectangle(new VisualBrush(oroot), null, new Rect(off.X / dpi.DpiScaleX, off.Y / dpi.DpiScaleY, oroot.ActualWidth, oroot.ActualHeight));
                bmp.Render(v);
            }
            catch { }
        }
        // open menus and popups (own little windows): drawn where they are on screen
        // open menus (popups): the test window is off screen, so Windows moves popups onto the screen;
        // they are drawn under the element they belong to instead
        foreach (PresentationSource src in PresentationSource.CurrentSources)
        {
            if (src.RootVisual is not FrameworkElement pr || pr.GetType().Name != "PopupRoot" || !pr.IsVisible || pr.ActualWidth < 1) continue;
            try
            {
                var target = (pr.Parent as System.Windows.Controls.Primitives.Popup)?.PlacementTarget as FrameworkElement
                             ?? ((pr.Parent as System.Windows.Controls.Primitives.Popup)?.Child as System.Windows.Controls.ContextMenu)?.PlacementTarget as FrameworkElement;
                var at = new Point(20, 20);
                if (target != null && target.IsDescendantOf(root))
                {
                    var p = target.TransformToAncestor(root).Transform(new Point(0, target.ActualHeight));
                    at = new Point(Math.Min(p.X, root.ActualWidth - pr.ActualWidth - 4), p.Y + 2);
                    if (at.Y + pr.ActualHeight > root.ActualHeight) at.Y = Math.Max(0, p.Y - target.ActualHeight - pr.ActualHeight - 2);
                }
                var v = new DrawingVisual();
                using (var dc = v.RenderOpen())
                    dc.DrawRectangle(new VisualBrush(pr), null, new Rect(at.X, at.Y, pr.ActualWidth, pr.ActualHeight));
                bmp.Render(v);
            }
            catch (Exception ex) { Log.Warn("snap popup: " + ex.Message); }
        }
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}
