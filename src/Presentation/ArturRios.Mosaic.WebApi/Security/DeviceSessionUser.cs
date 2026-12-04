using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Security;
using ArturRios.Util.WebApi.Security.Interfaces;

namespace ArturRios.Mosaic.WebApi.Security;

/// <summary>
///     The device a request or a hub connection comes from, as its access token names it. Read in a controller
///     or the hub with <c>HttpContext.GetUser&lt;DeviceSessionUser&gt;()</c>.
/// </summary>
public sealed class DeviceSessionUser(DeviceSessionIdentity identity) : IAuthenticatedUser
{
    public DeviceSessionIdentity Identity { get; } = identity;

    public Guid AccountId => Identity.AccountId;

    public Guid DeviceId => Identity.DeviceId;

    public DeviceKind Kind => Identity.Kind;

    /// <summary>The device's identifier: the "user" the library authenticates is a device.</summary>
    public Guid Id => Identity.DeviceId;

    /// <summary>The device's kind, for <c>RoleRequirement</c>: full devices and agent devices.</summary>
    public int RoleId => (int)Identity.Kind;
}
