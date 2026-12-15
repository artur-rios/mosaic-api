using ArturRios.Mediator.Command;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Command.Input;

/// <summary>
///     Changing the plan (UC-73 steps 2 and 3, AF-01): <c>POST /api/subscription/change</c> with <c>{ plan, period }</c>.
/// </summary>
/// <remarks>The account and the device's kind come from the device's access token, never from the request.</remarks>
public class ChangePlanCommand : BaseCommand
{
    /// <summary>The calling device's account, from its access token.</summary>
    public Guid AccountId { get; set; }

    /// <summary>The calling device's kind, from its access token: only a full device changes the plan (§7).</summary>
    public DeviceKind DeviceKind { get; set; } = DeviceKind.Full;

    /// <summary><c>Sync</c>, <c>SyncPlus</c> or <c>SyncPro</c>, as <c>GET /api/server</c> names them.</summary>
    public string? Plan { get; set; }

    /// <summary><c>Monthly</c> or <c>Yearly</c>.</summary>
    public string? Period { get; set; }
}

/// <summary>Keeping the plan, cancelling a scheduled change (UC-73 AF-04): <c>DELETE /api/subscription/change</c>.</summary>
public class KeepPlanCommand : BaseCommand
{
    /// <summary>The calling device's account, from its access token.</summary>
    public Guid AccountId { get; set; }

    /// <summary>The calling device's kind, from its access token: only a full device changes the plan (§7).</summary>
    public DeviceKind DeviceKind { get; set; } = DeviceKind.Full;
}
