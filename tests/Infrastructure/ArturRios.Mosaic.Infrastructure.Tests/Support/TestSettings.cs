using ArturRios.Mosaic.Infrastructure.Configuration;

namespace ArturRios.Mosaic.Infrastructure.Tests.Support;

/// <summary>A complete, valid set of settings, with obvious test values, to take away from or add to.</summary>
public static class TestSettings
{
    public const string SigningKey = "unit-tests-device-session-signing-key-0001";
    public const string PreviousSigningKey = "unit-tests-device-session-signing-key-0000";
    public const string WebhookSecret = "whsec_dW5pdC10ZXN0cy13ZWJob29rLXNlY3JldC0wMDAx";
    public const string ApiKey = "unit-tests-moneta-api-key-value";
    public const string MonetaUrl = "https://moneta.test/";
    public const string ScopeId = "8d4a6f3e-1c2b-4f5a-9e7d-0a1b2c3d4e5f";
    public const string JwksUrl = "http://heimdall.test/base/.well-known/jwks.json";
    public const string HeimdallIssuer = "heimdall-unit-tests";
    public const string HeimdallAudience = "heimdall-unit-tests-persons";
    public const string CallerKey = "unit-tests-heimdall-trusted-caller-key-0001";

    public static Dictionary<string, string?> Valid() => new()
    {
        ["MOSAIC_DATA_CONNECTIONSTRING"] = "Host=localhost;Database=mosaic;Username=mosaic;Password=unit-tests",
        ["MOSAIC_DATA_DATABASETYPE"] = "PostgreSql",
        ["MOSAIC_STORAGE_PATH"] = Path.Combine(Path.GetTempPath(), "mosaic-unit-tests-storage"),
        ["MOSAIC_HEIMDALL_BASE_URL"] = "http://heimdall.test/base",
        ["MOSAIC_HEIMDALL_SCOPE_ID"] = ScopeId,
        ["MOSAIC_HEIMDALL_JWKS_URL"] = JwksUrl,
        ["MOSAIC_HEIMDALL_TOKEN_ISSUER"] = HeimdallIssuer,
        ["MOSAIC_HEIMDALL_TOKEN_AUDIENCE"] = HeimdallAudience,
        ["MOSAIC_AUTH_SIGNING_KEY"] = SigningKey,
        ["MOSAIC_AUTH_ISSUER"] = "mosaic-unit-tests",
        ["MOSAIC_AUTH_AUDIENCE"] = "mosaic-unit-tests-devices"
    };

    public static Dictionary<string, string?> WithPayments()
    {
        var settings = Valid();
        settings["MOSAIC_PAYMENTS_ENABLED"] = "true";
        settings["MOSAIC_MONETA_BASE_URL"] = MonetaUrl;
        settings["MOSAIC_MONETA_API_KEY"] = ApiKey;
        settings["MOSAIC_MONETA_WEBHOOK_SECRET"] = WebhookSecret;
        settings["MOSAIC_MONETA_PRICE_IDS"] = PriceIds;
        settings["MOSAIC_MONETA_SUCCESS_URL"] = "https://mosaic.test/checkout/done";
        settings["MOSAIC_MONETA_CANCEL_URL"] = "https://mosaic.test/checkout/cancelled";

        return settings;
    }

    /// <summary>Every plan's monthly and yearly price, as <c>MOSAIC_MONETA_PRICE_IDS</c> maps them.</summary>
    public const string PriceIds =
        "sync:price-sync-monthly:price-sync-yearly,syncplus:price-syncplus-monthly:price-syncplus-yearly,"
        + "syncpro:price-syncpro-monthly:price-syncpro-yearly";

    public static SettingsReader Reader(IReadOnlyDictionary<string, string?> values) =>
        new(name => values.GetValueOrDefault(name));

    public static ServerSettings Read(IReadOnlyDictionary<string, string?> values) => ServerSettings.Read(Reader(values));
}
