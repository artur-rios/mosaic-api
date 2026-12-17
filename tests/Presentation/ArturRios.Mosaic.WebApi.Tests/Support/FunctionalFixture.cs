using ArturRios.Mosaic.WebApi;
using Npgsql;
using Testcontainers.PostgreSql;

namespace ArturRios.Mosaic.WebApi.Tests.Support;

/// <summary>
///     What every functional test shares: a real PostgreSQL in a container, migrated through the server's own
///     <c>--migrate</c>, a fake Heimdall on a local port, temporary storage and log directories, and the
///     environment the server reads its settings from. Test values only; none is used anywhere else.
/// </summary>
public sealed class FunctionalFixture : IAsyncLifetime
{
    public const string SigningKey = "functional-tests-device-session-signing-key-1";
    public const string PreviousSigningKey = "functional-tests-device-session-signing-key-0";
    public const string Issuer = "mosaic-functional-tests";
    public const string Audience = "mosaic-functional-tests-devices";
    public const string WebhookSecret = "whsec_ZnVuY3Rpb25hbC10ZXN0cy13ZWJob29rLWtleS0wMDE=";
    public const string MonetaApiKey = "functional-tests-moneta-api-key";

    /// <summary>
    ///     The major version the hosted service and the self-hosting Compose file run, pinned by digest. Durability
    ///     is off: nothing in it outlives the container.
    /// </summary>
    private const string PostgresImage =
        "postgres:19-alpine@sha256:cac45fb483caee3668946088a1c0532db89d5285c28dbfeac889b4068296e06f";

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder(PostgresImage)
        .WithCommand("-c", "fsync=off", "-c", "synchronous_commit=off", "-c", "full_page_writes=off")
        .Build();

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"mosaic-functional-{Guid.NewGuid():N}");

    public FakeHeimdall Heimdall { get; } = new();

    public string StorageRoot => Path.Combine(_directory, "storage");

    public string LogDirectory => Path.Combine(_directory, "logs");

    public string ConnectionString { get; private set; } = string.Empty;

    /// <summary>The settings every test starts from: payments off, metrics off, every required setting set.</summary>
    public IReadOnlyDictionary<string, string?> Environment { get; private set; } = new Dictionary<string, string?>();

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_directory);

        await _postgres.StartAsync();
        await Heimdall.StartAsync();

        ConnectionString = new NpgsqlConnectionStringBuilder(_postgres.GetConnectionString()) { Database = "mosaic" }
            .ConnectionString;

        Environment = new Dictionary<string, string?>
        {
            ["MOSAIC_DATA_CONNECTIONSTRING"] = ConnectionString,
            ["MOSAIC_DATA_DATABASETYPE"] = "PostgreSql",
            ["MOSAIC_STORAGE_PATH"] = StorageRoot,
            ["MOSAIC_HEIMDALL_BASE_URL"] = Heimdall.BaseUrl.ToString(),
            ["MOSAIC_HEIMDALL_SCOPE_ID"] = FakeHeimdall.ScopeId.ToString(),
            ["MOSAIC_HEIMDALL_JWKS_URL"] = new Uri(Heimdall.BaseUrl, FakeHeimdall.JwksPath).ToString(),
            ["MOSAIC_HEIMDALL_TOKEN_ISSUER"] = FakeHeimdall.Issuer,
            ["MOSAIC_HEIMDALL_TOKEN_AUDIENCE"] = FakeHeimdall.Audience,
            ["MOSAIC_AUTH_SIGNING_KEY"] = SigningKey,
            ["MOSAIC_AUTH_SIGNING_KEY_PREVIOUS"] = PreviousSigningKey,
            ["MOSAIC_AUTH_ISSUER"] = Issuer,
            ["MOSAIC_AUTH_AUDIENCE"] = Audience,
            ["MOSAIC_PAYMENTS_ENABLED"] = "false",
            ["MOSAIC_METRICS_PORT"] = "0",
            ["MOSAIC_LOG_PATH"] = LogDirectory
        };

        foreach (var (name, value) in Environment)
        {
            System.Environment.SetEnvironmentVariable(name, value);
        }

        var output = new StringWriter();
        var error = new StringWriter();

        if (Program.Run([Program.MigrateFlag], output, error) != 0)
        {
            throw new InvalidOperationException($"The migrations failed: {error}");
        }
    }

    /// <summary>
    ///     The settings Moneta needs, to add to <see cref="Environment" /> when a test turns payments on. Its address is
    ///     never reached: the tests answer for it with <see cref="FakeMoneta" />.
    /// </summary>
    public static IEnumerable<(string Name, string? Value)> PaymentsOn()
    {
        yield return ("MOSAIC_PAYMENTS_ENABLED", "true");
        yield return ("MOSAIC_MONETA_BASE_URL", FakeMoneta.BaseUrl);
        yield return ("MOSAIC_MONETA_API_KEY", MonetaApiKey);
        yield return ("MOSAIC_MONETA_WEBHOOK_SECRET", WebhookSecret);
        yield return ("MOSAIC_MONETA_PRICE_IDS", FakeMoneta.PriceIds);
        yield return ("MOSAIC_MONETA_SUCCESS_URL", "https://mosaic.test/checkout/done");
        yield return ("MOSAIC_MONETA_CANCEL_URL", "https://mosaic.test/checkout/cancelled");
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var name in Environment.Keys)
        {
            System.Environment.SetEnvironmentVariable(name, null);
        }

        await Heimdall.DisposeAsync();
        await _postgres.DisposeAsync();

        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}

[CollectionDefinition(Name)]
public sealed class FunctionalCollection : ICollectionFixture<FunctionalFixture>
{
    /// <summary>
    ///     One collection, so the tests run one after another: they share the process environment the server reads
    ///     its settings from.
    /// </summary>
    public const string Name = "Functional";
}
