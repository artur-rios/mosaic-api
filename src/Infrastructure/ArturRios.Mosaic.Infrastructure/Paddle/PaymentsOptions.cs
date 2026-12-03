using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Infrastructure.Configuration;

namespace ArturRios.Mosaic.Infrastructure.Paddle;

/// <summary>Paddle's two environments: the sandbox for development and homologation, live for production.</summary>
public enum PaddleEnvironment
{
    Sandbox,
    Production
}

/// <summary>
///     Whether the server takes payments, and with them Paddle's settings (Operations &amp; Infrastructure
///     Document §3, IR-23, IR-24).
/// </summary>
/// <remarks>
///     Payments are off unless <c>MOSAIC_PAYMENTS_ENABLED</c> is <c>true</c>, which only the hosted service
///     sets: a self-hosted server runs without them. With payments on, every Paddle setting is required, the
///     six plan prices included, and the server refuses to start while one is missing.
/// </remarks>
public sealed class PaymentsOptions
{
    public const string EnabledVariable = "MOSAIC_PAYMENTS_ENABLED";

    /// <summary>Payments off: no Paddle settings read, the notification endpoint answering 404.</summary>
    public static PaymentsOptions Disabled { get; } = new();

    public bool Enabled => Paddle is not null;

    /// <summary>Paddle's settings, present exactly when payments are on.</summary>
    public PaddleOptions? Paddle { get; init; }

    public static PaymentsOptions Read(SettingsReader settings) =>
        settings.Flag(EnabledVariable, fallback: false)
            ? new PaymentsOptions { Paddle = PaddleOptions.Read(settings) }
            : Disabled;
}

/// <summary>Paddle's settings, all required when payments are on.</summary>
public sealed class PaddleOptions
{
    public const string EnvironmentVariable = "MOSAIC_PADDLE_ENVIRONMENT";
    public const string ApiKeyVariable = "MOSAIC_PADDLE_API_KEY";
    public const string NotificationSecretVariable = "MOSAIC_PADDLE_NOTIFICATION_SECRET";
    public const string ClientTokenVariable = "MOSAIC_PADDLE_CLIENT_TOKEN";

    /// <summary>
    ///     How far a notification's timestamp may be from the server's clock, in seconds. Optional; 5 by
    ///     default, as NFR-23 states and Paddle's own SDKs use.
    /// </summary>
    public const string SignatureToleranceVariable = "MOSAIC_PADDLE_SIGNATURE_TOLERANCE_SECONDS";

    public const int DefaultSignatureToleranceSeconds = 5;

    /// <summary>Paddle's longest identifiers are a few dozen characters; a secret shorter than this is a typo.</summary>
    private const int MinimumSecretLength = 16;

    public PaddleEnvironment Environment { get; init; }

    /// <summary>The API key the server calls Paddle with. Secret, never logged.</summary>
    public string ApiKey { get; init; } = string.Empty;

    /// <summary>The secret notifications are signed with. Secret, never logged.</summary>
    public string NotificationSecret { get; init; } = string.Empty;

    /// <summary>The client-side token the app opens Paddle's checkout with. Public.</summary>
    public string ClientToken { get; init; } = string.Empty;

    public TimeSpan SignatureTolerance { get; init; } = TimeSpan.FromSeconds(DefaultSignatureToleranceSeconds);

    /// <summary>Paddle's price identifier of each plan and period (System Requirements Document §4.9.1).</summary>
    public IReadOnlyDictionary<(Plan Plan, BillingPeriod Period), string> Prices { get; init; } =
        new Dictionary<(Plan, BillingPeriod), string>();

    /// <summary>Paddle Billing's API address for <see cref="Environment" />.</summary>
    public Uri ApiBaseUrl => Environment == PaddleEnvironment.Production
        ? new Uri("https://api.paddle.com/")
        : new Uri("https://sandbox-api.paddle.com/");

    /// <summary>The variable naming a plan's price for a period, such as <c>MOSAIC_PADDLE_PRICE_SYNCPLUS_YEARLY</c>.</summary>
    public static string PriceVariable(Plan plan, BillingPeriod period) =>
        $"MOSAIC_PADDLE_PRICE_{plan.ToString().ToUpperInvariant()}_{period.ToString().ToUpperInvariant()}";

    public static PaddleOptions Read(SettingsReader settings)
    {
        var environmentValue = settings.Required(EnvironmentVariable);
        var environment = PaddleEnvironment.Sandbox;

        switch (environmentValue.ToLowerInvariant())
        {
            case "sandbox":
                break;
            case "production":
                environment = PaddleEnvironment.Production;
                break;
            case "":
                break;
            default:
                settings.Problem(EnvironmentVariable, "is neither sandbox nor production");
                break;
        }

        var prices = new Dictionary<(Plan, BillingPeriod), string>();

        foreach (var plan in Enum.GetValues<Plan>())
        {
            foreach (var period in Enum.GetValues<BillingPeriod>())
            {
                prices[(plan, period)] = settings.Required(PriceVariable(plan, period));
            }
        }

        return new PaddleOptions
        {
            Environment = environment,
            ApiKey = settings.RequiredSecret(ApiKeyVariable, MinimumSecretLength),
            NotificationSecret = settings.RequiredSecret(NotificationSecretVariable, MinimumSecretLength),
            ClientToken = settings.Required(ClientTokenVariable),
            SignatureTolerance = TimeSpan.FromSeconds(settings.Number(SignatureToleranceVariable,
                DefaultSignatureToleranceSeconds, 1, 300)),
            Prices = prices
        };
    }
}
