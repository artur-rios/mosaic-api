using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mosaic.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace ArturRios.Mosaic.Command.Keys;

/// <summary>The calling device as a key replacement's steps know it: its account's and its own internal keys.</summary>
public sealed record KeyReplacementCaller(long AccountId, long DeviceId);

/// <summary>
///     Who may take a key replacement's steps (UC-59): a full device of the account, signed in, that holds the
///     replacement's claim while it lasts. Every step that stores, seals or retires a key asks it first, so two full devices
///     never replace the vault's keys at once.
/// </summary>
public static class KeyReplacementAccess
{
    /// <summary>
    ///     The calling device <paramref name="deviceId" /> of the account <paramref name="accountId" />, when it is signed in;
    ///     <see langword="null" /> otherwise.
    /// </summary>
    public static async Task<KeyReplacementCaller?> CallerAsync(IAsyncReadOnlyRepository<Device, long> devices,
        Guid accountId, Guid deviceId, CancellationToken cancellationToken)
    {
        var device = await devices.Query()
            .Where(x => x.PublicId == deviceId && x.Account.PublicId == accountId && x.Session.EndedAt == null)
            .Select(x => new { x.Id, x.AccountId })
            .FirstOrDefaultAsync(cancellationToken);

        return device is null ? null : new KeyReplacementCaller(device.AccountId, device.Id);
    }

    /// <summary>Whether <paramref name="caller" /> holds its account's key replacement claim at <paramref name="now" />.</summary>
    public static Task<bool> HoldsClaimAsync(IAsyncReadOnlyRepository<KeyReplacementClaim, long> claims,
        KeyReplacementCaller caller, DateTimeOffset now, CancellationToken cancellationToken) =>
        claims.Query().AnyAsync(x => x.AccountId == caller.AccountId && x.DeviceId == caller.DeviceId
                                                                    && x.ExpiresAt > now, cancellationToken);

    /// <summary>Whether another device than <paramref name="caller" /> holds its account's claim at <paramref name="now" />.</summary>
    public static Task<bool> HeldElsewhereAsync(IAsyncReadOnlyRepository<KeyReplacementClaim, long> claims,
        long accountId, long? deviceId, DateTimeOffset now, CancellationToken cancellationToken) =>
        claims.Query().AnyAsync(x => x.AccountId == accountId && x.DeviceId != deviceId && x.ExpiresAt > now,
            cancellationToken);
}
