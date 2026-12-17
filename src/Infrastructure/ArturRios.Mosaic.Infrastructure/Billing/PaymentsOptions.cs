using ArturRios.Billing.Moneta.Registration;
using ArturRios.Mosaic.Infrastructure.CalendarFeeds;
using ArturRios.Mosaic.Infrastructure.Configuration;
using ArturRios.Mosaic.Shared.Billing;
using Microsoft.Extensions.DependencyInjection;

namespace ArturRios.Mosaic.Infrastructure.Billing;

/// <summary>
///     Whether the server takes payments, and with them the payment provider's settings (Operations &amp; Infrastructure
///     Document §3, IR-23, IR-24): Moneta, reached through <c>ArturRios.Billing.Moneta</c>.
/// </summary>
/// <remarks>
///     <para>
///         Payments are off unless <c>MOSAIC_PAYMENTS_ENABLED</c> is <c>true</c>, which only the hosted service sets: a
///         self-hosted server runs without them. With payments on, the <c>MOSAIC_MONETA_*</c> settings are read by the
///         package's own rules, the checkout's return addresses are required too, and the server refuses to start while
///         one is missing or malformed. A problem names the setting, never its value.
///     </para>
///     <para>
///         <c>MOSAIC_MONETA_TEST_API_URL</c> exists for the end-to-end tests alone, whose fake Moneta answers on the tests'
///         own network: it redirects the package's requests there, <c>MOSAIC_MONETA_BASE_URL</c> still passing the
///         package's rules. It is honoured only in the environment named <see cref="CalendarFeedOptions.TestEnvironment" />;
///         in any other it is ignored, and the server warns of it at start-up, so the API key is never sent anywhere but
///         Moneta.
///     </para>
/// </remarks>
public sealed class PaymentsOptions
{
    public const string EnabledVariable = "MOSAIC_PAYMENTS_ENABLED";

    /// <summary>The prefix of the package's settings: <c>MOSAIC_MONETA_BASE_URL</c> and the rest.</summary>
    public const string SettingsPrefix = "MOSAIC";

    public const string BaseUrlVariable = "MOSAIC_MONETA_BASE_URL";
    public const string ApiKeyVariable = "MOSAIC_MONETA_API_KEY";
    public const string WebhookSecretVariable = "MOSAIC_MONETA_WEBHOOK_SECRET";
    public const string PriceIdsVariable = "MOSAIC_MONETA_PRICE_IDS";
    public const string SuccessUrlVariable = "MOSAIC_MONETA_SUCCESS_URL";
    public const string CancelUrlVariable = "MOSAIC_MONETA_CANCEL_URL";
    public const string ReturnUrlVariable = "MOSAIC_MONETA_RETURN_URL";

    /// <summary>The end-to-end tests' fake Moneta, in place of Moneta's address (E2E environment only).</summary>
    public const string TestApiUrlVariable = "MOSAIC_MONETA_TEST_API_URL";

    /// <summary>Payments off: no provider settings read, the events endpoint answering 404.</summary>
    public static PaymentsOptions Disabled { get; } = new();

    /// <summary>Whether the server takes payments (<c>MOSAIC_PAYMENTS_ENABLED</c>).</summary>
    public bool Enabled { get; init; }

    /// <summary>
    ///     Moneta's settings, as the package read them, present when payments are on and the settings are valid: a server
    ///     whose settings are not never starts.
    /// </summary>
    public MonetaOptions? Moneta { get; init; }

    /// <summary>The package's registration options: Mosaic's plan codes.</summary>
    public static MonetaRegistrationOptions Registration { get; } = new() { PlanCodes = BillingPlans.Codes };

    /// <summary>The end-to-end tests' fake Moneta; <see langword="null" /> in every other environment.</summary>
    public Uri? TestApiUrl { get; init; }

    /// <summary>Whether <c>MOSAIC_MONETA_TEST_API_URL</c> is set outside the end-to-end tests, and so ignored.</summary>
    public bool TestApiUrlIgnored { get; init; }

    /// <summary>Reads the settings of a server running in <paramref name="environment" />.</summary>
    public static PaymentsOptions Read(SettingsReader settings, string environment)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (!settings.Flag(EnabledVariable, fallback: false))
        {
            return Disabled;
        }

        // Mosaic's checkouts are hosted pages, which need both return addresses.
        settings.Required(SuccessUrlVariable);
        settings.Required(CancelUrlVariable);

        var moneta = ReadMoneta(settings);
        var testApi = settings.Optional(TestApiUrlVariable);
        var inTests = string.Equals(environment, CalendarFeedOptions.TestEnvironment, StringComparison.OrdinalIgnoreCase);

        return new PaymentsOptions
        {
            Enabled = true,
            Moneta = moneta,
            TestApiUrl = testApi is not null && inTests ? ReadTestApiUrl(settings, testApi) : null,
            TestApiUrlIgnored = testApi is not null && !inTests
        };
    }

    /// <summary>
    ///     The package's options, read by its own registration on a throwaway service collection, so the settings are held
    ///     to exactly its rules; a problem of the configuration otherwise.
    /// </summary>
    private static MonetaOptions? ReadMoneta(SettingsReader settings)
    {
        var services = new ServiceCollection();

        try
        {
            services.AddMonetaBilling(settings.Optional, SettingsPrefix, Registration);
        }
        catch (InvalidOperationException exception)
        {
            // The package's message names the settings, never their values.
            settings.Problem("Moneta:", exception.Message);

            return null;
        }

        return services.Select(service => service.ImplementationInstance).OfType<MonetaOptions>().Single();
    }

    private static Uri? ReadTestApiUrl(SettingsReader settings, string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var url) || url.UserInfo.Length > 0
                                                                 || url.Scheme is not ("http" or "https"))
        {
            settings.Problem(TestApiUrlVariable, "is not an http or https address");

            return null;
        }

        return url;
    }
}
