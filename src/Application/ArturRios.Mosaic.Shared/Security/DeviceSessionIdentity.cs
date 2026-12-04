using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Shared.Security;

/// <summary>Who a device session's access token speaks for: the account, the device and its kind.</summary>
/// <param name="AccountId">The account's public identifier.</param>
/// <param name="DeviceId">The device's public identifier.</param>
/// <param name="Kind">Whether the device is a full device or an agent device.</param>
public sealed record DeviceSessionIdentity(Guid AccountId, Guid DeviceId, DeviceKind Kind);
