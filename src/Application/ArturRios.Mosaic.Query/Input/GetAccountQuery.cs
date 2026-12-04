using ArturRios.Mediator.Query;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Query.Input;

/// <summary>
///     The calling device's account details (UC-07, FR-AC-14): <c>GET /api/accounts/me</c>. Both identifiers come from
///     the device's access token, so a device reads only its own account.
/// </summary>
public class GetAccountQuery : BaseQuery
{
    /// <summary>The calling device's account.</summary>
    public Guid AccountId { get; init; }

    /// <summary>The calling device's kind: an agent device may not read the account (System Requirements Document §7).</summary>
    public DeviceKind DeviceKind { get; init; } = DeviceKind.Full;
}
