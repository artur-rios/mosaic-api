using System.Text.Json.Serialization;
using ArturRios.Mediator.Query;

namespace ArturRios.Mosaic.Query.Output;

/// <summary>
///     An item's current revision (UC-15 step 5): what the endpoint puts in its headers, and the encrypted content it
///     streams as its body. Nothing of it is logged (NFR-10).
/// </summary>
public class ItemContentQueryOutput : QueryOutput
{
    public Guid Id { get; init; }

    public long Revision { get; init; }

    /// <summary>The revision this one was based on; none for an item's first.</summary>
    public long? BaseRevision { get; init; }

    public Guid ContentKeyId { get; init; }

    /// <summary>The device that signed the revision, which the receiving device looks up in the device list (FR-SY-21).</summary>
    public Guid DeviceId { get; init; }

    /// <summary>The Ed25519 signature, in base64.</summary>
    public string Signature { get; init; } = string.Empty;

    public DateTimeOffset? TrashedAt { get; init; }

    public long Size { get; init; }

    /// <summary>The encrypted content, open for reading; the endpoint disposes of it.</summary>
    [JsonIgnore]
    public Stream? Content { get; init; }
}
