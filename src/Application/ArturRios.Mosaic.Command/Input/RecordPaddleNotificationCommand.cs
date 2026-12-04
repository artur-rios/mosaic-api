using ArturRios.Mediator.Command;

namespace ArturRios.Mosaic.Command.Input;

/// <summary>
///     A notification Paddle posted to <c>POST /api/paddle/notifications</c>, exactly as it arrived: its raw
///     body and its <c>Paddle-Signature</c> header. The body is never logged (NFR-10).
/// </summary>
public class RecordPaddleNotificationCommand : BaseCommand
{
    /// <summary>The request body, byte for byte: the signature covers these bytes, not a re-serialization.</summary>
    public byte[] RawBody { get; init; } = [];

    /// <summary>The <c>Paddle-Signature</c> header, or <see langword="null" /> when the request has none.</summary>
    public string? Signature { get; init; }
}
