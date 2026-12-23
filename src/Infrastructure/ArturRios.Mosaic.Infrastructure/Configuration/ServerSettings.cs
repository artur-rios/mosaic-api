using System.Net;
using ArturRios.Mosaic.Infrastructure.Billing;
using ArturRios.Mosaic.Infrastructure.CalendarFeeds;
using ArturRios.Mosaic.Infrastructure.Heimdall;
using ArturRios.Mosaic.Infrastructure.RateLimiting;
using ArturRios.Mosaic.Infrastructure.Security;
using ArturRios.Mosaic.Infrastructure.Storage;
using ArturRios.Mosaic.Shared.Accounts;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Pairings;
using ArturRios.Mosaic.Shared.Sync;

namespace ArturRios.Mosaic.Infrastructure.Configuration;

/// <summary>
///     Every setting the server reads at start-up (Operations &amp; Infrastructure Document §3), read and checked
///     in one pass, so start-up and <c>--validate-configuration</c> name every problem at once.
/// </summary>
/// <remarks>
///     The settings the later use cases need (subscriptions) are read by those use cases; the README lists them all.
/// </remarks>
public sealed class ServerSettings
{
    public const string LogPathVariable = "MOSAIC_LOG_PATH";
    public const string LogRetentionDaysVariable = "MOSAIC_LOG_RETENTION_DAYS";
    public const string MetricsPortVariable = "MOSAIC_METRICS_PORT";
    public const string CorsOriginsVariable = "MOSAIC_CORS_ORIGINS";

    /// <summary>
    ///     The reverse proxies whose <c>X-Forwarded-For</c> and <c>X-Forwarded-Proto</c> are believed: addresses
    ///     and CIDR networks, comma-separated. Without one, every caller is seen, rate limited and logged as the
    ///     proxy's address.
    /// </summary>
    public const string TrustedProxiesVariable = "MOSAIC_TRUSTED_PROXIES";

    /// <summary>
    ///     <c>true</c> when Cloudflare's proxy stands in front of the trusted proxy: the visitor is then the entry of
    ///     <c>X-Forwarded-For</c> just before the last, which is a Cloudflare address shared by unrelated visitors.
    /// </summary>
    public const string CloudflareProxiedVariable = "MOSAIC_CLOUDFLARE_PROXIED";

    /// <summary>
    ///     Every account's storage quota on a server without payments, in bytes; unset for no limit. Ignored with
    ///     payments, where the plan's quota applies (Operations &amp; Infrastructure Document §3).
    /// </summary>
    public const string AccountQuotaVariable = "MOSAIC_QUOTA_ACCOUNT_BYTES";

    /// <summary>
    ///     The largest item a device may upload on a server without payments, in bytes; unset for no limit. Ignored with
    ///     payments, where the plan's item limit applies (FR-SY-13).
    /// </summary>
    public const string ItemLimitVariable = "MOSAIC_QUOTA_ITEM_BYTES";

    /// <summary>The variables that name the environment the server runs in, the first set winning: Production without.</summary>
    public static readonly string[] EnvironmentVariables = ["ASPNETCORE_ENVIRONMENT", "DOTNET_ENVIRONMENT"];

    public const int DefaultMetricsPort = 9464;
    public const int DefaultLogRetentionDays = 30;

    public required DatabaseSettings Database { get; init; }
    public required StorageOptions Storage { get; init; }
    public required HeimdallOptions Heimdall { get; init; }
    public required DeviceSessionOptions DeviceSessions { get; init; }
    public required PaymentsOptions Payments { get; init; }
    public required RateLimitOptions RateLimits { get; init; }

    /// <summary>Whether accounts have plans and, without payments, their configured quota.</summary>
    public AccountLimits AccountLimits { get; init; } = AccountLimits.Unlimited;

    /// <summary>How long a pairing's QR code and code work (UC-11), from <c>MOSAIC_PAIRING_LIFETIME_SECONDS</c>.</summary>
    public PairingSettings Pairings { get; init; } = PairingSettings.Default;

    /// <summary>How long the Trash keeps an item before the daily purge (UC-53), from <c>MOSAIC_TRASH_RETENTION_DAYS</c>.</summary>
    public TrashSettings Trash { get; init; } = TrashSettings.Default;

    /// <summary>
    ///     How long an ended subscription's vault is kept (UC-76), from <c>MOSAIC_SUBSCRIPTION_VAULT_RETENTION_DAYS</c>.
    /// </summary>
    public SubscriptionSettings Subscriptions { get; init; } = SubscriptionSettings.Default;

    /// <summary>The calendar pass-through's bounds (UC-43), from <c>MOSAIC_CALENDAR_FEED_*</c>.</summary>
    public CalendarFeedOptions CalendarFeed { get; init; } = CalendarFeedOptions.Default;

    public string LogPath { get; init; } = "logs";
    public TimeSpan LogRetention { get; init; } = TimeSpan.FromDays(DefaultLogRetentionDays);

    /// <summary>The private metrics port, or <c>0</c> when metrics are off.</summary>
    public int MetricsPort { get; init; } = DefaultMetricsPort;

    /// <summary>The web version's origins, as the browser sends them (<c>https://mosaic.example</c>).</summary>
    public IReadOnlyList<string> CorsOrigins { get; init; } = [];

    public IReadOnlyList<IPAddress> TrustedProxies { get; init; } = [];
    public IReadOnlyList<System.Net.IPNetwork> TrustedNetworks { get; init; } = [];

    /// <summary>Whether <see cref="CloudflareProxiedVariable" /> says Cloudflare's proxy is in front.</summary>
    public bool BehindCloudflare { get; init; }

    /// <summary>What is wrong with the settings; empty when the server may start.</summary>
    public IReadOnlyList<string> Problems { get; init; } = [];

    public bool IsValid => Problems.Count == 0;

    public static ServerSettings FromEnvironment() => Read(SettingsReader.FromEnvironment());

    public static ServerSettings Read(SettingsReader settings)
    {
        var database = DatabaseSettings.Read(settings);
        var storage = StorageOptions.Read(settings);
        var heimdall = HeimdallOptions.Read(settings);
        var sessions = DeviceSessionOptions.Read(settings);
        var rateLimits = RateLimitOptions.Read(settings);
        var quota = settings.Optional(AccountQuotaVariable) is null
            ? (long?)null
            : settings.Number(AccountQuotaVariable, 0, 1, long.MaxValue);
        var itemLimit = settings.Optional(ItemLimitVariable) is null
            ? (long?)null
            : settings.Number(ItemLimitVariable, 0, 1, long.MaxValue);
        var logPath = settings.Optional(LogPathVariable) ?? "logs";
        var logRetention = TimeSpan.FromDays(settings.Number(LogRetentionDaysVariable, DefaultLogRetentionDays, 1, 3650));
        var metricsPort = (int)settings.Number(MetricsPortVariable, DefaultMetricsPort, 0, 65535);
        var origins = ReadOrigins(settings);
        var (proxies, networks) = ReadProxies(settings);
        var behindCloudflare = settings.Flag(CloudflareProxiedVariable, false);
        var environment = EnvironmentVariables.Select(settings.Optional).FirstOrDefault(value => value is not null)
                          ?? "Production";
        var calendarFeed = CalendarFeedOptions.Read(settings, environment);
        var payments = PaymentsOptions.Read(settings, environment);

        return new ServerSettings
        {
            Database = database,
            Storage = storage,
            Heimdall = heimdall,
            DeviceSessions = sessions,
            Payments = payments,
            RateLimits = rateLimits,
            AccountLimits = payments.Enabled
                ? new AccountLimits(true, null)
                : new AccountLimits(false, quota, itemLimit),
            Pairings = new PairingSettings(TimeSpan.FromSeconds(settings.Number(PairingSettings.LifetimeVariable,
                PairingSettings.DefaultLifetimeSeconds, PairingSettings.MinimumLifetimeSeconds,
                PairingSettings.MaximumLifetimeSeconds))),
            Trash = new TrashSettings(TimeSpan.FromDays(settings.Number(TrashSettings.RetentionDaysVariable,
                TrashSettings.DefaultRetentionDays, TrashSettings.MinimumRetentionDays,
                TrashSettings.MaximumRetentionDays))),
            Subscriptions = new SubscriptionSettings(
                TimeSpan.FromDays(settings.Number(SubscriptionSettings.VaultRetentionDaysVariable,
                    SubscriptionSettings.DefaultVaultRetentionDays, SubscriptionSettings.MinimumVaultRetentionDays,
                    SubscriptionSettings.MaximumVaultRetentionDays)),
                TimeSpan.FromDays(settings.Number(SubscriptionSettings.DowngradeWarningDaysVariable,
                    SubscriptionSettings.DefaultDowngradeWarningDays, SubscriptionSettings.MinimumDowngradeWarningDays,
                    SubscriptionSettings.MaximumDowngradeWarningDays))),
            CalendarFeed = calendarFeed,
            LogPath = logPath,
            LogRetention = logRetention,
            MetricsPort = metricsPort,
            CorsOrigins = origins,
            TrustedProxies = proxies,
            TrustedNetworks = networks,
            BehindCloudflare = behindCloudflare,
            Problems = [.. settings.Problems]
        };
    }

    /// <summary>Throws <see cref="InvalidConfigurationException" /> when <see cref="Problems" /> is not empty.</summary>
    public ServerSettings EnsureValid() => IsValid ? this : throw new InvalidConfigurationException(Problems);

    private static List<string> ReadOrigins(SettingsReader settings)
    {
        List<string> origins = [];

        foreach (var entry in Entries(settings.Optional(CorsOriginsVariable)))
        {
            if (Uri.TryCreate(entry, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
                                                                   && uri.AbsolutePath == "/" && uri.Query.Length == 0)
            {
                origins.Add(uri.GetLeftPart(UriPartial.Authority));
            }
            else
            {
                settings.Problem(CorsOriginsVariable, "holds an entry that is not an origin such as https://mosaic.example");
            }
        }

        return origins;
    }

    private static (List<IPAddress>, List<System.Net.IPNetwork>) ReadProxies(SettingsReader settings)
    {
        List<IPAddress> proxies = [];
        List<System.Net.IPNetwork> networks = [];

        foreach (var entry in Entries(settings.Optional(TrustedProxiesVariable)))
        {
            if (entry.Contains('/') && System.Net.IPNetwork.TryParse(entry, out var network))
            {
                networks.Add(network);
            }
            else if (!entry.Contains('/') && IPAddress.TryParse(entry, out var address))
            {
                proxies.Add(address);
            }
            else
            {
                settings.Problem(TrustedProxiesVariable, "holds an entry that is neither an address nor a CIDR network");
            }
        }

        return (proxies, networks);
    }

    private static string[] Entries(string? value) =>
        (value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
