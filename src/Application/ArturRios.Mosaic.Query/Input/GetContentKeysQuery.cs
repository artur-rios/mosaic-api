using ArturRios.Mediator.Query;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Query.Input;

/// <summary>
///     The calling device's vault content keys (UC-10 step 3, FR-VK-15): <c>GET /api/keys</c>. Both identifiers come from
///     the device's access token, so a device reads only its own account's keys, and only the keys sealed to itself.
/// </summary>
public class GetContentKeysQuery : BaseQuery
{
    /// <summary>The calling device's account.</summary>
    public Guid AccountId { get; init; }

    /// <summary>The calling device, whose sealed keys (UC-11) are answered.</summary>
    public Guid DeviceId { get; init; }

    /// <summary>
    ///     The calling device's kind: only a full device receives the content keys wrapped by the vault key (System
    ///     Requirements Document §7); an agent device receives only the keys sealed to it.
    /// </summary>
    public DeviceKind DeviceKind { get; init; } = DeviceKind.Full;
}
