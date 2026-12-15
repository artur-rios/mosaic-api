using ArturRios.Mediator.Query;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Query.Input;

/// <summary>
///     What a change of plan would do (UC-73 step 1): <c>POST /api/subscription/change/preview</c> with
///     <c>{ plan, period }</c>, before the User confirms it.
/// </summary>
/// <remarks>The account and the device's kind come from the device's access token, never from the request.</remarks>
public class PreviewPlanChangeQuery : BaseQuery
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
