using ArturRios.Mosaic.Data.Configuration;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Security;
using ArturRios.Util.Test.Functional;
using ArturRios.Util.Test.Scopes;
using Microsoft.Extensions.DependencyInjection;

namespace ArturRios.Mosaic.WebApi.Tests.Support;

/// <summary>
///     The base of the functional tests: starts the server as <c>Program</c> starts it, on the fixture's
///     environment plus whatever a test sets in <see cref="Env" />, and undoes both when the test ends.
/// </summary>
[Collection(FunctionalCollection.Name)]
public abstract class FunctionalTest : IDisposable
{
    private readonly List<IDisposable> _hosts = [];

    protected FunctionalTest(FunctionalFixture fixture)
    {
        Fixture = fixture;

        // Each test starts with a Heimdall that knows no one and answers as its contract says.
        fixture.Heimdall.Reset();
    }

    protected FunctionalFixture Fixture { get; }

    /// <summary>Settings for the next server this test starts; restored when the test ends.</summary>
    protected EnvironmentVariableScope Env { get; } = new();

    protected static CancellationToken Token => TestContext.Current.CancellationToken;

    protected WebApiHost<Program> StartServer(Action<WebApiHostOptions>? configure = null)
    {
        var options = new WebApiHostOptions { EnvironmentName = "local" };
        configure?.Invoke(options);

        var host = WebApiHost<Program>.Start(options);
        _hosts.Add(host);

        return host;
    }

    protected static string IssueToken(WebApiHost<Program> host, DeviceKind kind = DeviceKind.Full,
        Guid? accountId = null, Guid? deviceId = null) =>
        host.Services.GetRequiredService<IAccessTokenIssuer>()
            .Issue(new DeviceSessionIdentity(accountId ?? Guid.NewGuid(), deviceId ?? Guid.NewGuid(), kind)).Token;

    /// <summary>Runs <paramref name="query" /> on the server's own database context.</summary>
    protected static async Task<T> QueryDatabaseAsync<T>(WebApiHost<Program> host, Func<AppDbContext, Task<T>> query)
    {
        await using var scope = host.Services.CreateAsyncScope();

        return await query(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    public void Dispose()
    {
        foreach (var host in _hosts)
        {
            host.Dispose();
        }

        Env.Dispose();
        GC.SuppressFinalize(this);
    }
}
