using ArturRios.Mediator.Query;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Query.Input;

/// <summary>
///     The calling device's vault envelopes (UC-10 step 2, FR-VK-07): <c>GET /api/vault</c>. Both identifiers come from
///     the device's access token, so a device reads only its own account's envelopes.
/// </summary>
public class GetVaultQuery : BaseQuery
{
    /// <summary>The calling device's account.</summary>
    public Guid AccountId { get; init; }

    /// <summary>
    ///     The calling device's kind: an agent device may not read the envelopes, and never receives the vault key (System
    ///     Requirements Document §7).
    /// </summary>
    public DeviceKind DeviceKind { get; init; } = DeviceKind.Full;
}
