namespace ArturRios.Mosaic.Shared.Payments;

/// <summary>What checking a notification's <c>Paddle-Signature</c> found.</summary>
public enum PaddleSignatureCheck
{
    /// <summary>Signed with the notification secret, within the time tolerance.</summary>
    Valid,

    /// <summary>No <c>Paddle-Signature</c> header.</summary>
    Missing,

    /// <summary>A header that is not <c>ts=…;h1=…</c>.</summary>
    Malformed,

    /// <summary>No <c>h1</c> signature matches the notification secret.</summary>
    Mismatch,

    /// <summary>The timestamp is further from the server's clock than the tolerance (NFR-23).</summary>
    Stale
}
