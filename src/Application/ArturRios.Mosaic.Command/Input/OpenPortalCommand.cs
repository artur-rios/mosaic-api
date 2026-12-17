using ArturRios.Mediator.Command;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Command.Input;

/// <summary>
///     Opening the payment provider's customer area for the account's subscription (UC-74 step 1, FR-BL-08):
///     <c>POST /api/subscription/portal</c>, without a body.
/// </summary>
/// <remarks>The account and the device's kind come from the device's access token, never from the request.</remarks>
public class OpenPortalCommand : BaseCommand
{
    /// <summary>The calling device's account, from its access token.</summary>
    public Guid AccountId { get; set; }

    /// <summary>The calling device's kind, from its access token: only a full device manages billing (§7).</summary>
    public DeviceKind DeviceKind { get; set; } = DeviceKind.Full;
}
