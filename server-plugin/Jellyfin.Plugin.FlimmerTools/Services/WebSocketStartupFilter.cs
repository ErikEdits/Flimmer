using System;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.FlimmerTools.Services;

/// <summary>
/// Puts a small middleware in front of Jellyfin's pipeline that passes WebSocket connections of a tool's
/// web interface through. Jellyfin's own WebSocket handler would otherwise take them and ask for a token.
/// All other requests go on unchanged.
/// </summary>
public class WebSocketStartupFilter : IStartupFilter
{
    /// <inheritdoc />
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        return app =>
        {
            app.UseWebSockets();
            app.Use(async (HttpContext ctx, Func<System.Threading.Tasks.Task> nextMiddleware) =>
            {
                if (ctx.WebSockets.IsWebSocketRequest
                    && (ctx.Request.Path.Value?.Contains("/FlimmerTools/Web/", StringComparison.OrdinalIgnoreCase) ?? false))
                {
                    var proxy = ctx.RequestServices.GetRequiredService<WebProxy>();
                    var runs = ctx.RequestServices.GetRequiredService<RunManager>();
                    if (await proxy.TryHandleWebSocketAsync(ctx, runs).ConfigureAwait(false))
                    {
                        return;
                    }
                }

                await nextMiddleware().ConfigureAwait(false);
            });
            next(app);
        };
    }
}
