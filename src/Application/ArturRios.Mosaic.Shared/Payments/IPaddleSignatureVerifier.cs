namespace ArturRios.Mosaic.Shared.Payments;

/// <summary>
///     Checks the <c>Paddle-Signature</c> header of a notification (UC-75, NFR-23) against its raw body, before
///     anything else is done with it.
/// </summary>
public interface IPaddleSignatureVerifier
{
    /// <summary>Checks <paramref name="signatureHeader" /> against <paramref name="rawBody" />, exactly as received.</summary>
    PaddleSignatureCheck Verify(string? signatureHeader, ReadOnlySpan<byte> rawBody);
}
