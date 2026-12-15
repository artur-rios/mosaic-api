using ArturRios.Mediator.Command;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Command.Input;

/// <summary>
///     Starting a checkout for a plan and a period (UC-72 step 2, FR-BL-03): <c>POST /api/subscription/checkout</c> with
///     <c>{ plan, period }</c>.
/// </summary>
/// <remarks>The account and the device's kind come from the device's access token, never from the request.</remarks>
public class StartCheckoutCommand : BaseCommand
{
    /// <summary>The calling device's account, from its access token.</summary>
    public Guid AccountId { get; set; }

    /// <summary>The calling device's kind, from its access token: only a full device subscribes (§7).</summary>
    public DeviceKind DeviceKind { get; set; } = DeviceKind.Full;

    /// <summary><c>Sync</c>, <c>SyncPlus</c> or <c>SyncPro</c>, as <c>GET /api/server</c> names them.</summary>
    public string? Plan { get; set; }

    /// <summary><c>Monthly</c> or <c>Yearly</c>.</summary>
    public string? Period { get; set; }
}
