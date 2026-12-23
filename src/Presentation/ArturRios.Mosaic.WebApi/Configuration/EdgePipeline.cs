using ArturRios.Mosaic.WebApi.Hubs;
using ArturRios.Mosaic.WebApi.Metrics;
using Microsoft.Net.Http.Headers;

namespace ArturRios.Mosaic.WebApi.Configuration;

/// <summary>
///     What runs ahead of Util.WebApi's standard pipeline, which has no place for it: the metrics port's own
///     endpoints, the forwarded headers of the trusted proxies, and the hub's access token.
/// </summary>
public sealed class EdgePipeline(MetricsOptions metrics, TrustedForwardedHeaders forwarding) : IStartupFilter
{
    /// <summary>The query parameter a browser's WebSocket carries the access token in, which it cannot put in a header.</summary>
    public const string AccessTokenQueryParameter = "access_token";

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        // First, so nothing on the metrics port reaches the API: no authentication, no rate limit, no CORS.
        app.UseMosaicMetrics(metrics);

        // Before anything reads the caller's address or scheme. The standard pipeline runs it again; by then the
        // trusted hop is consumed, so the second run changes nothing. Behind Cloudflare the header is first reduced to
        // the visitor, so the second run changes nothing either, even for a visitor inside a trusted network.
        if (forwarding.KeepsOnlyTheVisitor)
        {
            app.Use((context, next) =>
            {
                TrustedForwardedHeaders.KeepOnlyTheVisitor(context.Request.Headers);

                return next(context);
            });
        }

        app.UseForwardedHeaders();

        app.Use(CopyHubAccessToken);

        next(app);
    };

    /// <summary>
    ///     A WebSocket opened from a browser cannot carry an <c>Authorization</c> header, so SignalR sends the
    ///     access token as <c>?access_token=</c>. On the hub's paths only, and only when there is no header,
    ///     the token is moved to the header, where the authentication middleware reads it. The query string is
    ///     never logged (see <see cref="LoggingConfiguration" />).
    /// </summary>
    private static Task CopyHubAccessToken(HttpContext context, RequestDelegate next)
    {
        if (context.Request.Path.StartsWithSegments(SyncHub.Path, StringComparison.OrdinalIgnoreCase)
            && !context.Request.Headers.ContainsKey(HeaderNames.Authorization)
            && context.Request.Query.TryGetValue(AccessTokenQueryParameter, out var token)
            && !string.IsNullOrWhiteSpace(token))
        {
            context.Request.Headers.Authorization = $"Bearer {token}";
        }

        return next(context);
    }
}
