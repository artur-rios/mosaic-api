using ArturRios.Mediator.Command;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Command.Input;

/// <summary>
///     Deleting an item in the Trash permanently (UC-52 step 2, FR-TR-04): <c>DELETE /api/items/{id}</c>. The calling
///     device's account, identifier and kind come from its access token, which the controller sets and never binds from
///     the request, so a device only ever deletes an item of its own account (AF-02).
/// </summary>
public class DeleteItemCommand : BaseCommand
{
    /// <summary>The calling device's account, from its access token.</summary>
    public Guid AccountId { get; set; }

    /// <summary>The calling device, from its access token: the one device not told of its own deletion.</summary>
    public Guid DeviceId { get; set; }

    /// <summary>The calling device's kind, from its access token: an agent device deletes nothing (AF-03, FR-SY-22).</summary>
    public DeviceKind DeviceKind { get; set; } = DeviceKind.Full;

    /// <summary>The item, from the route.</summary>
    public Guid ItemId { get; set; }
}
