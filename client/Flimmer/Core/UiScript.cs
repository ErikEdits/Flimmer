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
                    case "exit": App.Quit(); return;
                }
                Log.Info($"script: {line}");
            }
            catch (Exception ex) { Log.Warn($"script '{line}': {ex.Message}"); }
            await Task.Delay(150);
        }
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

    public static void Snap(Window w, string path)
    {
        if (w.Content is not FrameworkElement root) return;
        root.UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(w);
        var bmp = new RenderTargetBitmap((int)(root.ActualWidth * dpi.DpiScaleX), (int)(root.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var bg = new DrawingVisual();
        using (var dc = bg.RenderOpen())
            dc.DrawRectangle(w.Background ?? Brushes.Black, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        bmp.Render(bg);
        bmp.Render(root);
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
