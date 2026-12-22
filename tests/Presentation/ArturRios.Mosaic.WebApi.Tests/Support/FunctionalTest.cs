using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Sessions;
using ArturRios.Mosaic.Data.Configuration;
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

    /// <summary>
    ///     Signs a new device of a new account in on <paramref name="host" />'s database, as a sign-in ends (FR-AC-09),
    ///     and answers it with its tokens: an access token the server accepts, of a session that has not ended.
    /// </summary>
    protected static async Task<SignedInDevice> SignInDeviceAsync(WebApiHost<Program> host, Guid? identityId = null)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var key = Convert.ToBase64String(Enumerable.Repeat((byte)6, 32).ToArray());

        var device = await scope.ServiceProvider.GetRequiredService<DeviceSignIn>().SignInAsync(
            identityId ?? Guid.NewGuid(),
            new RegisterDeviceInput
            {
                Name = "Functional test device",
                Platform = "Linux",
                Client = "Cli",
                EncryptionPublicKey = key,
                SigningPublicKey = key
            },
            Token);

        return device ?? throw new InvalidOperationException("The device could not be signed in.");
    }

    /// <summary>The access token of a device just signed in on <paramref name="host" />.</summary>
    protected static async Task<string> IssueTokenAsync(WebApiHost<Program> host) =>
        (await SignInDeviceAsync(host)).Access.Token;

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
