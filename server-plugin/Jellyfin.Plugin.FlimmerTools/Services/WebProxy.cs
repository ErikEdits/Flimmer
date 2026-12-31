using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.FlimmerTools.Services;

/// <summary>
/// Passes a program's own web interface (on a local port of the server) through Jellyfin,
/// under /FlimmerTools/Web/{run}/{secret}/. Absolute links are rewritten to stay under that prefix.
/// </summary>
public sealed class WebProxy : IDisposable
{
    private const long MaxRewrite = 16 * 1024 * 1024;

    private static readonly HashSet<string> HopHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Connection", "Keep-Alive", "Proxy-Authenticate", "Proxy-Authorization", "TE", "Trailer", "Transfer-Encoding",
        "Upgrade", "Host", "Accept-Encoding", "Content-Length", "Authorization", "X-Emby-Authorization", "X-Emby-Token", "X-MediaBrowser-Token"
    };

    private static readonly HashSet<string> DropResponseHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Connection", "Keep-Alive", "Transfer-Encoding", "Upgrade", "Content-Length", "X-Frame-Options", "Strict-Transport-Security", "Alt-Svc"
    };

    private static readonly Regex AttrRegex = new(@"(\s(?:href|src|action|formaction|poster|data|data-src|data-href)\s*=\s*[""']?)/(?!/)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex CssUrlRegex = new(@"(url\(\s*[""']?)/(?!/)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex CssImportRegex = new(@"(@import\s+[""'])/(?!/)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex HeadRegex = new(@"<head(\s[^>]*)?>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex FrameAncestorsRegex = new(@"frame-ancestors[^;]*;?", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly HttpClient _http;
    private readonly ILogger<WebProxy> _logger;

    /// <summary>Initializes a new instance of the <see cref="WebProxy"/> class.</summary>
    /// <param name="logger">Logger.</param>
    public WebProxy(ILogger<WebProxy> logger)
    {
        _logger = logger;
        _http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None,
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30)
        })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    /// <summary>Forwards one request (HTTP or WebSocket).</summary>
    /// <param name="ctx">Request context.</param>
    /// <param name="port">Local port of the program.</param>
    /// <param name="prefix">Public path prefix, e.g. /FlimmerTools/Web/abc/def (with Jellyfin's base URL).</param>
    /// <param name="path">Rest of the path (without leading slash).</param>
    /// <returns>Task.</returns>
    public async Task ForwardAsync(HttpContext ctx, int port, string prefix, string path)
    {
        var query = ctx.Request.QueryString.HasValue ? ctx.Request.QueryString.Value : string.Empty;
        var target = "http://127.0.0.1:" + port + "/" + path + query;

        if (ctx.WebSockets.IsWebSocketRequest)
        {
            await ForwardWebSocketAsync(ctx, port, "/" + path + query).ConfigureAwait(false);
            return;
        }

        using var req = new HttpRequestMessage(new HttpMethod(ctx.Request.Method), target);
        var hasBody = ctx.Request.ContentLength > 0 || ctx.Request.Headers.ContainsKey("Transfer-Encoding");
        if (hasBody)
        {
            req.Content = new StreamContent(ctx.Request.Body);
        }

        foreach (var h in ctx.Request.Headers)
        {
            if (HopHeaders.Contains(h.Key) || h.Key.StartsWith(":", StringComparison.Ordinal))
            {
                continue;
            }

            if (!req.Headers.TryAddWithoutValidation(h.Key, h.Value.ToArray()) && req.Content != null)
            {
                req.Content.Headers.TryAddWithoutValidation(h.Key, h.Value.ToArray());
            }
        }

        req.Headers.Host = "127.0.0.1:" + port;
        req.Headers.TryAddWithoutValidation("X-Forwarded-Prefix", prefix);
        req.Headers.TryAddWithoutValidation("X-Script-Name", prefix);
        req.Headers.TryAddWithoutValidation("X-Forwarded-Host", ctx.Request.Host.Value);
        req.Headers.TryAddWithoutValidation("X-Forwarded-Proto", ctx.Request.Scheme);

        HttpResponseMessage resp;
        try
        {
            resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ctx.RequestAborted).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            if (!ctx.Response.HasStarted)
            {
                ctx.Response.StatusCode = 502;
                ctx.Response.ContentType = "text/html; charset=utf-8";
                await ctx.Response.WriteAsync(
                    "<html><body style=\"font-family:sans-serif;background:#101010;color:#ddd;padding:2em\"><h3>Keine Antwort auf Port " + port + "</h3><p>Das Programm hat dort (noch) keine Weboberfläche oder ist beendet.</p></body></html>",
                    ctx.RequestAborted).ConfigureAwait(false);
            }

            return;
        }

        using (resp)
        {
            ctx.Response.StatusCode = (int)resp.StatusCode;
            foreach (var h in resp.Headers.Concat(resp.Content.Headers))
            {
                if (DropResponseHeaders.Contains(h.Key))
                {
                    continue;
                }

                var values = h.Value.ToArray();
                if (h.Key.Equals("Location", StringComparison.OrdinalIgnoreCase))
                {
                    values = values.Select(v => RewriteLocation(v, port, prefix)).ToArray();
                }
                else if (h.Key.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase))
                {
                    values = values.Select(v => RewriteCookie(v, prefix)).ToArray();
                }
                else if (h.Key.Equals("Content-Security-Policy", StringComparison.OrdinalIgnoreCase))
                {
                    values = values.Select(v => FrameAncestorsRegex.Replace(v, string.Empty)).ToArray();
                }

                ctx.Response.Headers[h.Key] = values;
            }

            var type = resp.Content.Headers.ContentType?.MediaType ?? string.Empty;
            var isHtml = type.Equals("text/html", StringComparison.OrdinalIgnoreCase);
            var isCss = type.Equals("text/css", StringComparison.OrdinalIgnoreCase);
            var encoded = resp.Content.Headers.ContentEncoding.Count > 0;
            var length = resp.Content.Headers.ContentLength;
            if ((isHtml || isCss) && !encoded && (length == null || length < MaxRewrite) && ctx.Request.Method != "HEAD")
            {
                var bytes = await resp.Content.ReadAsByteArrayAsync(ctx.RequestAborted).ConfigureAwait(false);
                var charset = resp.Content.Headers.ContentType?.CharSet;
                Encoding enc;
                try
                {
                    enc = string.IsNullOrEmpty(charset) ? Encoding.UTF8 : Encoding.GetEncoding(charset.Trim('"'));
                }
                catch (ArgumentException)
                {
                    enc = Encoding.UTF8;
                }

                var text = enc.GetString(bytes);
                text = isHtml ? RewriteHtml(text, prefix) : RewriteCss(text, prefix);
                var outBytes = enc.GetBytes(text);
                ctx.Response.ContentLength = outBytes.Length;
                await ctx.Response.Body.WriteAsync(outBytes, ctx.RequestAborted).ConfigureAwait(false);
                return;
            }

            if (length != null)
            {
                ctx.Response.ContentLength = length;
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(ctx.RequestAborted).ConfigureAwait(false);
            try
            {
                await stream.CopyToAsync(ctx.Response.Body, 64 * 1024, ctx.RequestAborted).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException)
            {
                // browser closed the page
            }
        }
    }

    /// <summary>
    /// Handles WebSocket requests to /FlimmerTools/Web/{run}/{secret}/… before Jellyfin's own WebSocket handler
    /// (which takes every WebSocket request and wants a Jellyfin token).
    /// </summary>
    /// <param name="ctx">Request context.</param>
    /// <param name="runs">Run manager.</param>
    /// <returns>True when handled.</returns>
    public async Task<bool> TryHandleWebSocketAsync(HttpContext ctx, RunManager runs)
    {
        const string Marker = "/FlimmerTools/Web/";
        var path = ctx.Request.Path.Value ?? string.Empty;
        var i = path.IndexOf(Marker, StringComparison.OrdinalIgnoreCase);
        if (i < 0)
        {
            return false;
        }

        var parts = path[(i + Marker.Length)..].Split('/', 3);
        if (parts.Length < 2)
        {
            return false;
        }

        var run = runs.Get(parts[0]);
        if (run == null || run.WebPort == null || run.State != "running"
            || !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(parts[1]), Encoding.ASCII.GetBytes(run.WebSecret)))
        {
            ctx.Response.StatusCode = 404;
            return true;
        }

        var raw = ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpRequestFeature>()?.RawTarget ?? (ctx.Request.PathBase + ctx.Request.Path).ToString();
        var marker = "/" + run.Id + "/" + run.WebSecret;
        var at = raw.IndexOf(marker, StringComparison.Ordinal);
        var rest = at >= 0 ? raw[(at + marker.Length)..] : "/" + (parts.Length > 2 ? parts[2] : string.Empty);
        var q = rest.IndexOf('?', StringComparison.Ordinal);
        if (q >= 0)
        {
            rest = rest[..q];
        }

        if (!rest.StartsWith('/'))
        {
            rest = "/" + rest;
        }

        await ForwardWebSocketAsync(ctx, run.WebPort.Value, rest + ctx.Request.QueryString.Value).ConfigureAwait(false);
        return true;
    }

    private async Task ForwardWebSocketAsync(HttpContext ctx, int port, string pathAndQuery)
    {
        using var upstream = new ClientWebSocket();
        var requested = ctx.WebSockets.WebSocketRequestedProtocols;
        foreach (var p in requested)
        {
            upstream.Options.AddSubProtocol(p);
        }

        upstream.Options.SetRequestHeader("Origin", "http://127.0.0.1:" + port);
        if (ctx.Request.Headers.TryGetValue("Cookie", out var cookie))
        {
            upstream.Options.SetRequestHeader("Cookie", cookie.ToString());
        }

        try
        {
            await upstream.ConnectAsync(new Uri("ws://127.0.0.1:" + port + pathAndQuery), ctx.RequestAborted).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Werkzeuge: websocket to port {Port} failed", port);
            ctx.Response.StatusCode = 502;
            return;
        }

        using var browser = await ctx.WebSockets.AcceptWebSocketAsync(upstream.SubProtocol).ConfigureAwait(false);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
        var a = PumpAsync(browser, upstream, cts.Token);
        var b = PumpAsync(upstream, browser, cts.Token);
        await Task.WhenAny(a, b).ConfigureAwait(false);
        await cts.CancelAsync().ConfigureAwait(false);
        foreach (var ws in new WebSocket[] { browser, upstream })
        {
            try
            {
                if (ws.State == WebSocketState.Open || ws.State == WebSocketState.CloseReceived)
                {
                    await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, string.Empty, CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                // already closed
            }
        }
    }

    private static async Task PumpAsync(WebSocket from, WebSocket to, CancellationToken ct)
    {
        var buf = new byte[64 * 1024];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var r = await from.ReceiveAsync(buf, ct).ConfigureAwait(false);
                if (r.MessageType == WebSocketMessageType.Close)
                {
                    await to.CloseOutputAsync(from.CloseStatus ?? WebSocketCloseStatus.NormalClosure, from.CloseStatusDescription, ct).ConfigureAwait(false);
                    return;
                }

                await to.SendAsync(new ArraySegment<byte>(buf, 0, r.Count), r.MessageType, r.EndOfMessage, ct).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // one side closed
        }
    }

    private static string RewriteLocation(string value, int port, string prefix)
    {
        if (value.StartsWith('/') && !value.StartsWith("//", StringComparison.Ordinal))
        {
            return value.StartsWith(prefix + "/", StringComparison.Ordinal) ? value : prefix + value;
        }

        foreach (var host in new[] { "http://127.0.0.1:" + port, "http://localhost:" + port, "http://0.0.0.0:" + port, "http://[::1]:" + port })
        {
            if (value.StartsWith(host, StringComparison.OrdinalIgnoreCase))
            {
                var rest = value[host.Length..];
                return prefix + (rest.StartsWith('/') ? rest : "/" + rest);
            }
        }

        return value;
    }

    private static string RewriteCookie(string value, string prefix)
    {
        var parts = value.Split(';').Select(p => p.Trim()).Where(p => !p.StartsWith("Domain=", StringComparison.OrdinalIgnoreCase)).ToList();
        var hasPath = false;
        for (var i = 1; i < parts.Count; i++)
        {
            if (parts[i].StartsWith("Path=", StringComparison.OrdinalIgnoreCase))
            {
                var p = parts[i][5..];
                parts[i] = "Path=" + (p.StartsWith(prefix, StringComparison.Ordinal) ? p : prefix + (p.StartsWith('/') ? p : "/" + p));
                hasPath = true;
            }
        }

        if (!hasPath)
        {
            parts.Add("Path=" + prefix + "/");
        }

        return string.Join("; ", parts);
    }

    // Puts the prefix in front of "/path"; leaves paths alone that already carry it (programs that honour X-Forwarded-Prefix).
    private static string PrefixPaths(Regex regex, string text, string prefix) =>
        regex.Replace(text, m =>
        {
            var slash = m.Index + m.Length - 1;
            return string.CompareOrdinal(text, slash, prefix + "/", 0, prefix.Length + 1) == 0 ? m.Value : m.Groups[1].Value + prefix + "/";
        });

    private static string RewriteCss(string css, string prefix)
    {
        css = PrefixPaths(CssUrlRegex, css, prefix);
        return PrefixPaths(CssImportRegex, css, prefix);
    }

    private static string RewriteHtml(string html, string prefix)
    {
        html = PrefixPaths(AttrRegex, html, prefix);
        html = RewriteCss(html, prefix);
        var script = "<script>" + Shim.Replace("__PREFIX__", prefix.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal), StringComparison.Ordinal) + "</script>";
        var m = HeadRegex.Match(html);
        return m.Success ? html.Insert(m.Index + m.Length, script) : script + html;
    }

    // Keeps absolute paths ("/api/…") under the prefix for requests the page makes from JavaScript.
    private const string Shim = @"(function(){var P=""__PREFIX__"";
function fx(u){if(typeof u!==""string"")return u;if(u.charAt(0)===""/""&&u.charAt(1)!==""/""&&u!==P&&u.indexOf(P+""/"")!==0)return P+u;
try{var U=new URL(u,location.href);if(U.host===location.host&&U.pathname!==P&&U.pathname.indexOf(P+""/"")!==0&&/^(https?|wss?):$/.test(U.protocol)&&u.indexOf(""//"")>=0){U.pathname=P+U.pathname;return U.toString();}}catch(e){}return u;}
var of=window.fetch;if(of){window.fetch=function(i,o){if(typeof i===""string"")i=fx(i);else if(i&&i.url&&typeof Request!==""undefined""&&i instanceof Request){var n=fx(i.url);if(n!==i.url)i=new Request(n,i);}else if(i&&i.href){i=fx(i.href);}return of.call(this,i,o);};}
var xo=XMLHttpRequest.prototype.open;XMLHttpRequest.prototype.open=function(){if(arguments.length>1)arguments[1]=fx(String(arguments[1]));return xo.apply(this,arguments);};
var WS=window.WebSocket;if(WS){var W=function(u,p){u=String(u);if(u.charAt(0)===""/""&&u.charAt(1)!==""/"")u=(location.protocol===""https:""?""wss://"":""ws://"")+location.host+fx(u);else u=fx(u);return p===undefined?new WS(u):new WS(u,p);};W.prototype=WS.prototype;W.CONNECTING=0;W.OPEN=1;W.CLOSING=2;W.CLOSED=3;window.WebSocket=W;}
var ES=window.EventSource;if(ES){var E=function(u,c){return new ES(fx(String(u)),c);};E.prototype=ES.prototype;window.EventSource=E;}
[""pushState"",""replaceState""].forEach(function(k){var o=history[k];if(o)history[k]=function(s,t,u){return o.call(this,s,t,(u===undefined||u===null)?u:fx(String(u)));};});
var sa=Element.prototype.setAttribute;Element.prototype.setAttribute=function(n,v){var l=String(n).toLowerCase();if(l===""src""||l===""href""||l===""action""||l===""poster"")v=fx(String(v));return sa.call(this,n,v);};
[[window.HTMLImageElement,""src""],[window.HTMLScriptElement,""src""],[window.HTMLLinkElement,""href""],[window.HTMLAnchorElement,""href""],[window.HTMLIFrameElement,""src""],[window.HTMLFormElement,""action""],[window.HTMLSourceElement,""src""],[window.HTMLMediaElement,""src""]].forEach(function(x){if(!x[0])return;var d=Object.getOwnPropertyDescriptor(x[0].prototype,x[1]);if(!d||!d.set)return;Object.defineProperty(x[0].prototype,x[1],{configurable:true,enumerable:d.enumerable,get:d.get,set:function(v){d.set.call(this,fx(String(v)));}});});
})();";

    /// <inheritdoc />
    public void Dispose() => _http.Dispose();
}
