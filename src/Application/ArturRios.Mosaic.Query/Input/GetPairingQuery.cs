using ArturRios.Mediator.Query;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Query.Input;

/// <summary>
///     A pairing as the device that opened it reads it (UC-11 step 4): <c>GET /api/pairings/{id}</c>. The account, the
///     device and its kind come from the device's access token: only the device that opened it reads it.
/// </summary>
public class GetPairingQuery : BaseQuery
{
    public Guid AccountId { get; init; }

    public Guid DeviceId { get; init; }

    public DeviceKind CallerKind { get; init; } = DeviceKind.Full;

    public Guid PairingId { get; init; }
}
