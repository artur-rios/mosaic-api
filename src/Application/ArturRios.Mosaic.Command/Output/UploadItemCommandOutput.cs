using ArturRios.Mediator.Command;

namespace ArturRios.Mosaic.Command.Output;

/// <summary>
///     An upload's answer (UC-15 step 3): the revision stored, or what the app needs to act on a refusal: the current
///     revision of a stale one (AF-01), the sizes and limits of one too large (AF-04, AF-05), and whether the server offers
///     plans (AF-04, AF-10). Only what applies is set.
/// </summary>
public class UploadItemCommandOutput : CommandOutput
{
    /// <summary>The item.</summary>
    public Guid Id { get; init; }

    /// <summary>The number of the revision stored.</summary>
    public long? Revision { get; init; }

    /// <summary>On a stale upload: the item's current revision; <see langword="null" /> when the vault has no such item.</summary>
    public long? CurrentRevision { get; init; }

    /// <summary>The encrypted content's size, in bytes, when it was read.</summary>
    public long? Size { get; init; }

    /// <summary>On an item too large: the item limit, in bytes.</summary>
    public long? ItemBytes { get; init; }

    /// <summary>On a full quota: what the account stores now, in bytes.</summary>
    public long? StoredBytes { get; init; }

    /// <summary>On a full quota: the account's quota, in bytes.</summary>
    public long? QuotaBytes { get; init; }

    /// <summary>Whether the server takes payments, so the app offers its plans (UC-72, UC-73).</summary>
    public bool PaymentsEnabled { get; init; }
}
