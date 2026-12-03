using ArturRios.Jwt;
using ArturRios.Mosaic.Infrastructure.Configuration;

namespace ArturRios.Mosaic.Infrastructure.Security;

/// <summary>
///     How the server signs and checks its device sessions' access tokens (Operations &amp; Infrastructure
///     Document §3, IR-04): HMAC-SHA256 with <c>MOSAIC_AUTH_SIGNING_KEY</c>, for the configured issuer and
///     audience.
/// </summary>
/// <remarks>
///     <para>
///         <b>Rotation.</b> <c>MOSAIC_AUTH_SIGNING_KEY_PREVIOUS</c> keeps sessions alive across a change of key:
///         new tokens are signed with the current key alone, and tokens signed with the previous one stay valid
///         until they expire. To rotate, move the current key to the previous variable, set a new current key
///         and restart; once an access token's lifetime has passed, clear the previous variable and restart
///         again. Renewal tokens are not signed, so a rotation never touches them.
///     </para>
///     <para>
///         A key is at least 32 characters of printable ASCII (HMAC-SHA256 needs 256 bits), such as the output
///         of <c>openssl rand -base64 48</c>. Neither key is ever logged or printed.
///     </para>
/// </remarks>
public sealed class DeviceSessionOptions
{
    public const string SigningKeyVariable = "MOSAIC_AUTH_SIGNING_KEY";
    public const string PreviousSigningKeyVariable = "MOSAIC_AUTH_SIGNING_KEY_PREVIOUS";
    public const string IssuerVariable = "MOSAIC_AUTH_ISSUER";
    public const string AudienceVariable = "MOSAIC_AUTH_AUDIENCE";
    public const string AccessTokenSecondsVariable = "MOSAIC_AUTH_ACCESS_TOKEN_SECONDS";
    public const string RenewalTokenDaysVariable = "MOSAIC_AUTH_RENEWAL_TOKEN_DAYS";

    public const int MinimumKeyLength = 32;

    /// <summary>Fifteen minutes: an access token expires within minutes (NFR-09).</summary>
    public const int DefaultAccessTokenSeconds = 900;

    public const int DefaultRenewalTokenDays = 30;

    public string SigningKey { get; init; } = string.Empty;

    public string? PreviousSigningKey { get; init; }

    public string Issuer { get; init; } = string.Empty;

    public string Audience { get; init; } = string.Empty;

    public TimeSpan AccessTokenLifetime { get; init; } = TimeSpan.FromSeconds(DefaultAccessTokenSeconds);

    /// <summary>How long a renewal token works, for the session use cases that issue them (UC-02, UC-05).</summary>
    public TimeSpan RenewalTokenLifetime { get; init; } = TimeSpan.FromDays(DefaultRenewalTokenDays);

    /// <summary>The keys a token is accepted with: the current one, then the previous one during a rotation.</summary>
    public IReadOnlyList<JwtKey> ValidationKeys =>
        PreviousSigningKey is null || PreviousSigningKey == SigningKey
            ? [new JwtKey("current", SigningKey)]
            : [new JwtKey("current", SigningKey), new JwtKey("previous", PreviousSigningKey)];

    public static DeviceSessionOptions Read(SettingsReader settings) => new()
    {
        SigningKey = settings.RequiredSecret(SigningKeyVariable, MinimumKeyLength),
        PreviousSigningKey = settings.OptionalSecret(PreviousSigningKeyVariable, MinimumKeyLength),
        Issuer = settings.Required(IssuerVariable),
        Audience = settings.Required(AudienceVariable),
        AccessTokenLifetime = TimeSpan.FromSeconds(
            settings.Number(AccessTokenSecondsVariable, DefaultAccessTokenSeconds, 60, 3600)),
        RenewalTokenLifetime = TimeSpan.FromDays(
            settings.Number(RenewalTokenDaysVariable, DefaultRenewalTokenDays, 1, 365))
    };
}
