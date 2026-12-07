using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Domain.Sync;

/// <summary>Why the server refuses an agent device's upload (UC-15 AF-09, FR-SY-22).</summary>
public enum AgentRefusal
{
    /// <summary>Nothing: the device may make the change.</summary>
    None,

    /// <summary>The item is not one of its projects', or would leave them.</summary>
    OutsideProjects,

    /// <summary>The change puts the item in the Trash or takes it out: an agent device deletes nothing.</summary>
    Deletion
}

/// <summary>
///     What an agent device may receive and change on the server (System Requirements Document §7, FR-SY-22): only the
///     items encrypted with its projects' content keys, the keys granted to it, and no deletion. A full device is held to
///     none of these.
/// </summary>
public static class AgentDeviceRules
{
    /// <summary>
    ///     Whether a device of <paramref name="kind" />, holding the content keys <paramref name="projectKeyIds" />, may
    ///     store a revision encrypted with <paramref name="contentKeyId" />, trashed at <paramref name="trashedAt" />, over
    ///     <paramref name="current" /> (none for a new item).
    /// </summary>
    public static AgentRefusal CheckUpload(DeviceKind kind, IReadOnlySet<long> projectKeyIds, Item? current,
        long contentKeyId, DateTimeOffset? trashedAt)
    {
        if (kind == DeviceKind.Full)
        {
            return AgentRefusal.None;
        }

        if (!projectKeyIds.Contains(contentKeyId) || (current is not null && !projectKeyIds.Contains(current.ContentKeyId)))
        {
            return AgentRefusal.OutsideProjects;
        }

        return trashedAt is not null || current?.TrashedAt is not null ? AgentRefusal.Deletion : AgentRefusal.None;
    }

    /// <summary>
    ///     Whether a device of <paramref name="kind" /> may delete an item permanently (UC-52 AF-03, FR-SY-22): an agent
    ///     device deletes nothing.
    /// </summary>
    public static AgentRefusal CheckDeletion(DeviceKind kind) =>
        kind == DeviceKind.Full ? AgentRefusal.None : AgentRefusal.Deletion;

    /// <summary>Whether a device of <paramref name="kind" /> may receive an item encrypted with <paramref name="contentKeyId" />.</summary>
    public static bool MayReceive(DeviceKind kind, IReadOnlySet<long> projectKeyIds, long contentKeyId) =>
        kind == DeviceKind.Full || projectKeyIds.Contains(contentKeyId);
}
