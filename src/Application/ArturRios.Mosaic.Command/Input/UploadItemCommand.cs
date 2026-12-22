using ArturRios.Mediator.Command;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Command.Input;

/// <summary>
///     Uploading an item's revision (UC-15 steps 2–3, FR-SY-01): <c>PUT /api/items/{id}</c>, its encrypted content as the
///     request's body and the rest in its headers. The calling device's account, identifier and kind come from its access
///     token, which the controller sets and never binds from the request.
/// </summary>
public class UploadItemCommand : BaseCommand
{
    /// <summary>The calling device's account, from its access token.</summary>
    public Guid AccountId { get; set; }

    /// <summary>The calling device, which signed the revision, from its access token.</summary>
    public Guid DeviceId { get; set; }

    /// <summary>The calling device's kind, from its access token: an agent device is held to its projects (AF-09).</summary>
    public DeviceKind DeviceKind { get; set; } = DeviceKind.Full;

    /// <summary>The item, from the route.</summary>
    public Guid ItemId { get; set; }

    /// <summary>The revision the change was based on (<c>Mosaic-Base-Revision</c>); none for a new item.</summary>
    public long? BaseRevision { get; set; }

    /// <summary>The content key the item is encrypted with (<c>Mosaic-Content-Key</c>, FR-VK-16).</summary>
    public Guid ContentKeyId { get; set; }

    /// <summary>The device's Ed25519 signature in base64 (<c>Mosaic-Signature</c>, FR-SY-20).</summary>
    public string? Signature { get; set; }

    /// <summary>When the item was put in the Trash (<c>Mosaic-Trashed-At</c>); none when it is not there.</summary>
    public DateTimeOffset? TrashedAt { get; set; }

    /// <summary>The encrypted content, read once; never logged.</summary>
    public Stream? Content { get; set; }

    /// <summary>The content's length as the request announced it, when it did: a larger one is refused before it is read.</summary>
    public long? ContentLength { get; set; }
}
