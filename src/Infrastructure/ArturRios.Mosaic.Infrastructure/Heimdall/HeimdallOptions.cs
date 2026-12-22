using ArturRios.Mosaic.Infrastructure.Configuration;

namespace ArturRios.Mosaic.Infrastructure.Heimdall;

/// <summary>
///     How the server reaches Heimdall (Operations &amp; Infrastructure Document §3): its address and Mosaic's
///     scope there, the bounds every call is held to (IR-04), and what the tokens it relays are checked against.
/// </summary>
public sealed class HeimdallOptions
{
    public const string BaseUrlVariable = "MOSAIC_HEIMDALL_BASE_URL";
    public const string ScopeIdVariable = "MOSAIC_HEIMDALL_SCOPE_ID";
    public const string JwksUrlVariable = "MOSAIC_HEIMDALL_JWKS_URL";
    public const string TokenIssuerVariable = "MOSAIC_HEIMDALL_TOKEN_ISSUER";
    public const string TokenAudienceVariable = "MOSAIC_HEIMDALL_TOKEN_AUDIENCE";
    public const string CallerKeyVariable = "MOSAIC_HEIMDALL_CALLER_KEY";

    /// <summary>The shortest caller key Heimdall accepts.</summary>
    public const int MinimumCallerKeyLength = 32;

    /// <summary>The longest a call may take, connection included.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>The largest body read from an answer: Heimdall's answers are small JSON documents.</summary>
    public const long MaximumResponseBytes = 256 * 1024;

    /// <summary>Heimdall's address, ending in <c>/</c> so the calls' relative paths are resolved under it.</summary>
    public Uri BaseUrl { get; init; } = new("http://localhost/");

    /// <summary>The public identifier of Mosaic's scope in Heimdall.</summary>
    public Guid ScopeId { get; init; }

    /// <summary>Where Heimdall publishes the public keys of its ES256 tokens.</summary>
    public Uri JwksUrl { get; init; } = new("http://localhost/.well-known/jwks.json");

    /// <summary>The issuer of Heimdall's tokens.</summary>
    public string TokenIssuer { get; init; } = string.Empty;

    /// <summary>The audience of the full tokens of Heimdall's identities.</summary>
    public string TokenAudience { get; init; } = string.Empty;

    /// <summary>
    ///     Heimdall's trusted caller key, with which each call names the address of the end user it is made for,
    ///     so Heimdall rate-limits each user rather than the whole server; <see langword="null" /> when unset.
    /// </summary>
    public string? CallerKey { get; init; }

    public static HeimdallOptions Read(SettingsReader settings)
    {
        var baseUrl = settings.RequiredHttpUri(BaseUrlVariable);

        return new HeimdallOptions
        {
            BaseUrl = baseUrl.AbsoluteUri.EndsWith('/') ? baseUrl : new Uri(baseUrl.AbsoluteUri + "/"),
            ScopeId = settings.RequiredGuid(ScopeIdVariable),
            JwksUrl = settings.RequiredHttpUri(JwksUrlVariable),
            TokenIssuer = settings.Required(TokenIssuerVariable),
            TokenAudience = settings.Required(TokenAudienceVariable),
            CallerKey = settings.OptionalSecret(CallerKeyVariable, MinimumCallerKeyLength)
        };
    }
}
