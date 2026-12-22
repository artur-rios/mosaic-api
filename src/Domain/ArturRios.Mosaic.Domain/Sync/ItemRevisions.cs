using ArturRios.Mosaic.Domain.Entities;

namespace ArturRios.Mosaic.Domain.Sync;

/// <summary>The rule that decides whether an upload is based on an item's current revision (FR-SY-01, FR-SY-02).</summary>
public static class ItemRevisions
{
    /// <summary>
    ///     Whether <paramref name="baseRevision" /> is <paramref name="current" />'s current revision, or none for an item
    ///     the account does not have yet: only then is a revision stored; otherwise the upload is stale (UC-15 AF-01).
    /// </summary>
    public static bool IsCurrentBase(Item? current, long? baseRevision) =>
        current is null ? baseRevision is null : baseRevision == current.CurrentRevision;
}

/// <summary>
///     The limits an upload is held to (FR-SY-13, FR-SY-14): the item limit and the account's storage quota, in bytes;
///     <see langword="null" /> for no limit. The plan's on the hosted server, the configured ones on a self-hosted
///     server (FR-BL-14).
/// </summary>
public sealed record StorageLimits(long? ItemBytes, long? QuotaBytes)
{
    public static StorageLimits Unlimited { get; } = new(null, null);

    /// <summary>Whether an encrypted content of <paramref name="size" /> bytes is within the item limit.</summary>
    public bool ItemFits(long size) => ItemBytes is not { } limit || size <= limit;

    /// <summary>
    ///     Whether replacing a revision of <paramref name="replacedSize" /> bytes (0 for a new item) with one of
    ///     <paramref name="size" /> bytes keeps the account's stored total, <paramref name="storedBytes" /> now, within the
    ///     quota. An account over its quota (FR-BL-07) stores nothing until its total fits again.
    /// </summary>
    public bool QuotaFits(long storedBytes, long replacedSize, long size) =>
        QuotaBytes is not { } quota || storedBytes - replacedSize + size <= quota;
}
