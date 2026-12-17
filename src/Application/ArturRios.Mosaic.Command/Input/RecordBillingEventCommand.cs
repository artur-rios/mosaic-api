using ArturRios.Mediator.Command;

namespace ArturRios.Mosaic.Command.Input;

/// <summary>
///     An event the payment provider posted to <c>POST /api/billing/events</c>, exactly as it arrived: its headers and
///     its raw body. Neither is ever logged (NFR-10).
/// </summary>
public class RecordBillingEventCommand : BaseCommand
{
    /// <summary>The request's headers, by name, case ignored: the signature's among them.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The request body, as sent: the signature covers this text, not a re-serialization.</summary>
    public string RawBody { get; init; } = string.Empty;
}
