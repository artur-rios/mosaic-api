using System.Linq.Expressions;
using ArturRios.Mosaic.Domain.Entities;

namespace ArturRios.Mosaic.Shared.Moving;

/// <summary>
///     Where the vault was moved (UC-55 step 4), as the server answers it to the account's devices, so each one connects to
///     the new remote (step 5): the kind of remote, its address, when, and the device that moved it. Nothing secret is in
///     it; the address is the one the moving device gave.
/// </summary>
public class VaultMoveOutput
{
    /// <summary><c>Server</c>, <c>Device</c>, <c>Folder</c>, <c>Dropbox</c> or <c>OneDrive</c>.</summary>
    public string Kind { get; init; } = string.Empty;

    /// <summary>A server's address; <see langword="null" /> for a device.</summary>
    public string? Address { get; init; }

    public DateTimeOffset MovedAt { get; init; }

    /// <summary>The public identifier of the device that moved it.</summary>
    public Guid DeviceId { get; init; }

    /// <summary>Its name, which a move to a device (AF-05) shows: "The vault was moved to &lt;name&gt;".</summary>
    public string DeviceName { get; init; } = string.Empty;

    /// <summary>The answer for a move, read in one query with its device.</summary>
    public static Expression<Func<VaultMove, VaultMoveOutput>> Projection { get; } = move => new VaultMoveOutput
    {
        Kind = move.Kind.ToString(),
        Address = move.Address,
        MovedAt = move.MovedAt,
        DeviceId = move.Device.PublicId,
        DeviceName = move.Device.Name
    };
}
