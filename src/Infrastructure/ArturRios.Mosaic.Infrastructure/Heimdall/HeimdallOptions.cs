using ArturRios.Mosaic.Infrastructure.Configuration;

namespace ArturRios.Mosaic.Infrastructure.Heimdall;

/// <summary>
///     How the server reaches Heimdall (Operations &amp; Infrastructure Document §3): its address and Mosaic's
///     scope there, with the bounds every call is held to (IR-04).
/// </summary>
/// <remarks>
///     <c>MOSAIC_HEIMDALL_JWKS_URL</c>, <c>MOSAIC_HEIMDALL_TOKEN_ISSUER</c> and <c>MOSAIC_HEIMDALL_TOKEN_AUDIENCE</c>,
///     with which the server validates the ES256 tokens it relays against the public keys Heimdall publishes, and
///     the optional <c>MOSAIC_HEIMDALL_CALLER_KEY</c>, are read by the identity use cases that relay them (UC-01
///     onwards).
/// </remarks>
public sealed class HeimdallOptions
{
    public const string BaseUrlVariable = "MOSAIC_HEIMDALL_BASE_URL";
    public const string ScopeIdVariable = "MOSAIC_HEIMDALL_SCOPE_ID";

    /// <summary>The longest a call may take, connection included.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>The largest body read from an answer: Heimdall's answers are small JSON documents.</summary>
    public const long MaximumResponseBytes = 256 * 1024;

    /// <summary>Heimdall's address, ending in <c>/</c> so the calls' relative paths are resolved under it.</summary>
    public Uri BaseUrl { get; init; } = new("http://localhost/");

    /// <summary>The public identifier of Mosaic's scope in Heimdall.</summary>
    public Guid ScopeId { get; init; }

    public static HeimdallOptions Read(SettingsReader settings)
    {
        var baseUrl = settings.RequiredHttpUri(BaseUrlVariable);

        return new HeimdallOptions
        {
            BaseUrl = baseUrl.AbsoluteUri.EndsWith('/') ? baseUrl : new Uri(baseUrl.AbsoluteUri + "/"),
            ScopeId = settings.RequiredGuid(ScopeIdVariable)
        };
    }
}
