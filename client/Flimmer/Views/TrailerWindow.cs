using System.Net;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Flimmer.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Flimmer.Views;

/// <summary>Opens official YouTube trailers (from the Flimmer Companion plugin) inside the main window.</summary>
public static class TrailerWindow
{
    public static void Open(Window owner, List<FlimmerTrailer> trailers, string title)
    {
        if (trailers.Count == 0) return;
        Player.PlayerLauncher.Current?.Close();
        ((MainWindow)Application.Current.MainWindow).ShowPlayer(new TrailerView(trailers, title));
    }
}

/// <summary>Trailer player: a bar with title, trailer choice and close button above an embedded browser.</summary>
public sealed class TrailerView : DockPanel
{
    private readonly WebView2 _web = new();
    private readonly List<FlimmerTrailer> _trailers;

    /// <summary>The trailer view that is open right now (tests).</summary>
    public static TrailerView? Current { get; private set; }
    private string _folder = "";
    private bool _closed;

    public TrailerView(List<FlimmerTrailer> trailers, string title)
    {
        _trailers = trailers;
        Current = this;
        Background = Brushes.Black;
        var bar = new DockPanel { Background = (Brush)Application.Current.FindResource("Bg1"), Height = 52 };
        var close = new Button { Content = "\uE8BB", Style = (Style)Application.Current.FindResource("Icon"), ToolTip = Loc.T("Player.Close"), Margin = new Thickness(0, 0, 8, 0) };
        close.Click += (_, _) => Close();
        SetDock(close, Dock.Right);
        bar.Children.Add(close);
        var back = new Button { Content = "\uE72B", Style = (Style)Application.Current.FindResource("Icon"), ToolTip = Loc.T("Nav.Back"), Margin = new Thickness(8, 0, 4, 0) };
        back.Click += (_, _) => Close();
        SetDock(back, Dock.Left);
        bar.Children.Add(back);
        var picker = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        SetDock(picker, Dock.Right);
        if (trailers.Count > 1)
        {
            foreach (var t in trailers.Take(6))
            {
                var label = t.Name.Length > 28 ? t.Name[..28] + "…" : t.Name;
                if (t.Site == "Server") label += " · " + Loc.T("Trailer.OnServer");
                var b = new Button { Content = label, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(10, 4, 10, 4), FontSize = 12 };
                b.Click += (_, _) => Show(t);
                picker.Children.Add(b);
            }
        }
        bar.Children.Add(picker);
        bar.Children.Add(new TextBlock
        {
            Text = $"Trailer – {title}", FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)Application.Current.FindResource("Fg"), TextTrimming = TextTrimming.CharacterEllipsis,
        });
        SetDock(bar, Dock.Top);
        Children.Add(bar);
        Children.Add(_web);
        Loaded += async (_, _) => await InitAsync();
    }

    private async Task InitAsync()
    {
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, Paths.Ensure(Path.Combine(Paths.Cache, "webview")));
            await _web.EnsureCoreWebView2Async(env);
            if (_closed) return;
            _folder = Paths.Ensure(Path.Combine(Paths.Cache, "trailer-page"));
            // A real https origin for the embed (YouTube refuses embeds without a referrer)
            _web.CoreWebView2.SetVirtualHostNameToFolderMapping("flimmer.local", _folder, CoreWebView2HostResourceAccessKind.Allow);
            _web.CoreWebView2.Settings.AreDevToolsEnabled = false;
            if (Environment.GetEnvironmentVariable("FLIMMER_SILENT") == "1") _web.CoreWebView2.IsMuted = true; // tests: no sound
            _web.CoreWebView2.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri) { UseShellExecute = true });
            };
            Show(_trailers[0]);
        }
        catch (Exception ex)
        {
            Log.Warn("WebView2: " + ex.Message);
            // Fallback: open in the default browser
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_trailers[0].Url) { UseShellExecute = true });
            Close();
        }
    }

    private void Show(FlimmerTrailer t)
    {
        if (_web.CoreWebView2 == null) return;
        if (t.Site == "Server" && AppState.Api != null)
        {
            // stored on the Jellyfin server (plugin "download" mode): signed link, plays in the browser's own video view
            _web.CoreWebView2.Navigate(AppState.Api.BaseUrl + t.Url);
            return;
        }
        var key = WebUtility.HtmlEncode(string.IsNullOrEmpty(t.Key) ? t.Url.Split("v=").LastOrDefault() ?? "" : t.Key);
        var html = $$"""
            <!DOCTYPE html><html><head><meta charset="utf-8"><meta name="referrer" content="strict-origin-when-cross-origin">
            <style>html,body{margin:0;height:100%;background:#000;overflow:hidden}iframe{border:0;width:100%;height:100%}</style></head>
            <body><iframe src="https://www.youtube-nocookie.com/embed/{{key}}?autoplay=1&rel=0&modestbranding=1&hl=de"
              allow="autoplay; encrypted-media; picture-in-picture; fullscreen" allowfullscreen referrerpolicy="strict-origin-when-cross-origin"></iframe></body></html>
            """;
        File.WriteAllText(Path.Combine(_folder, "trailer.html"), html);
        _web.CoreWebView2.Navigate("https://flimmer.local/trailer.html?" + key);
    }

    /// <summary>Test hook: the browser's address and, for a stored trailer, the video's time and size.</summary>
    public async Task<string> StateAsync()
    {
        if (_web.CoreWebView2 == null) return "no browser";
        var js = "(()=>{const v=document.querySelector('video');return v?('video t='+v.currentTime.toFixed(1)+' dur='+(v.duration||0).toFixed(1)+' size='+v.videoWidth+'x'+v.videoHeight+' paused='+v.paused+' err='+(v.error?v.error.code:0)):'no video';})()";
        var r = await _web.CoreWebView2.ExecuteScriptAsync(js);
        var url = _web.CoreWebView2.Source;
        var q = url.IndexOf('?');
        return (q < 0 ? url : url[..q]) + " | " + r.Trim('"');
    }

    public async Task<bool> CaptureAsync(string path)
    {
        if (_web.CoreWebView2 == null) return false;
        await using var fs = File.Create(path);
        await _web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs);
        return true;
    }

    public void Close()
    {
        if (_closed) return;
        _closed = true;
        if (Current == this) Current = null;
        ((MainWindow)Application.Current.MainWindow).HidePlayer(this);
        _web.Dispose();
    }
}
