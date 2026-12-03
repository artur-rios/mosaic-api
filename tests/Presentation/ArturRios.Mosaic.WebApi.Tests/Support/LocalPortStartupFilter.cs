using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace ArturRios.Mosaic.WebApi.Tests.Support;

/// <summary>
///     Makes every request look as if it arrived on <paramref name="port" />, as Kestrel reports it, before any of
///     the server's own middleware runs. The in-memory test server reports no port at all, and the server tells
///     its private metrics port from the public one by the connection's local port alone.
/// </summary>
public sealed class LocalPortStartupFilter(int port) : IStartupFilter
{
    /// <summary>Registers the filter first, so it wraps every filter the server registers.</summary>
    public static void AddFirst(IServiceCollection services, int port) =>
        services.Insert(0, ServiceDescriptor.Singleton<IStartupFilter>(new LocalPortStartupFilter(port)));

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, nextMiddleware) =>
        {
            context.Connection.LocalPort = port;

            return nextMiddleware(context);
        });

        next(app);
    };
}
