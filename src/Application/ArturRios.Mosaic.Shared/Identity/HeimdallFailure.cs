namespace ArturRios.Mosaic.Shared.Identity;

/// <summary>
///     Why a call to Heimdall did not produce an answer the server can use. Either way the server fails closed:
///     the caller is answered 503 and never sees Heimdall's text (FR-AC-17).
/// </summary>
public enum HeimdallFailure
{
    /// <summary>The call produced an answer.</summary>
    None,

    /// <summary>Heimdall could not be reached, did not answer in time, or answered with a server error.</summary>
    Unavailable,

    /// <summary>Heimdall answered in a way its contract does not allow: a redirect, an oversized or unreadable body.</summary>
    UnexpectedResponse
}
