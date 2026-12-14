using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Transactions;
using ArturRios.Mosaic.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace ArturRios.Mosaic.Command.Keys;

/// <summary>What became of a change made under the key replacement's claim (<see cref="KeyReplacementLock" />).</summary>
public enum KeyReplacementLockOutcome
{
    /// <summary>The change is saved.</summary>
    Done,

    /// <summary>Another device holds the claim, or took it meanwhile: nothing is saved.</summary>
    HeldElsewhere,

    /// <summary>The change itself failed, or could not be saved: nothing is saved.</summary>
    Failed
}

/// <summary>
///     Changes to who holds which project key outside a key replacement (UC-60), kept from racing one (UC-59): the change is
///     saved in one transaction that holds the account's replacement claim for the calling device while it runs, and lets
///     it go before it commits, so the caller never needs to have claimed it.
/// </summary>
/// <remarks>
///     <para>
///         While another device holds the claim, nothing is changed. A device claiming meanwhile waits on the claim's
///         unique account index (or its expiry, a concurrency token, when it takes over an expired one) until the change
///         commits or rolls back, and then reads the keys and devices as the change left them: a successor is never sealed
///         without an agent device just given the project, nor to one just taken off it.
///     </para>
///     <para>
///         A device that holds the claim itself (it is replacing the keys) changes them inside its own claim, which stays
///         as it was. In every other case the claim the change took is gone once it ends, saved or rolled back alike.
///     </para>
/// </remarks>
public static class KeyReplacementLock
{
    /// <summary>
    ///     Runs <paramref name="change" /> for the calling device <paramref name="caller" /> at <paramref name="now" />, holding
    ///     the claim. <paramref name="change" /> throws to roll everything back, or answers the errors that do.
    /// </summary>
    public static async Task<(KeyReplacementLockOutcome Outcome, IReadOnlyList<string> Errors)> RunAsync(
        IAsyncRepository<KeyReplacementClaim, long> claims, IAsyncUnitOfWork unitOfWork, KeyReplacementCaller caller,
        DateTimeOffset now, Func<Task<IReadOnlyList<string>>> change)
    {
        var claim = await claims.Query().FirstOrDefaultAsync(x => x.AccountId == caller.AccountId, CancellationToken.None);

        if (claim is not null && claim.IsLive(now) && claim.DeviceId != caller.DeviceId)
        {
            return (KeyReplacementLockOutcome.HeldElsewhere, []);
        }

        var ownClaim = claim is not null && claim.IsHeldBy(caller.DeviceId, now);
        IReadOnlyList<string> failed = [];
        var lost = false;

        var saved = await unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            KeyReplacementClaim? taken = null;

            if (!ownClaim)
            {
                taken = await TakeAsync(claims, claim, caller, now);

                if (taken is null)
                {
                    lost = true;

                    throw new ChangeNotSavedException();
                }
            }

            failed = await change();

            if (failed.Count > 0)
            {
                throw new ChangeNotSavedException();
            }

            if (taken is not null && !(await claims.DeleteAsync(taken, CancellationToken.None)).Success)
            {
                failed = ["The claim could not be let go."];

                throw new ChangeNotSavedException();
            }
        }, CancellationToken.None);

        if (saved.Success)
        {
            return (KeyReplacementLockOutcome.Done, []);
        }

        return lost
            ? (KeyReplacementLockOutcome.HeldElsewhere, [])
            : (KeyReplacementLockOutcome.Failed, failed.Count > 0 ? failed : [.. saved.Errors]);
    }

    /// <summary>
    ///     Takes the claim for the change: a new one when the account has none, or the expired <paramref name="stored" />;
    ///     null when another device took it first.
    /// </summary>
    private static async Task<KeyReplacementClaim?> TakeAsync(IAsyncRepository<KeyReplacementClaim, long> claims,
        KeyReplacementClaim? stored, KeyReplacementCaller caller, DateTimeOffset now)
    {
        if (stored is null)
        {
            var created = new KeyReplacementClaim
            {
                AccountId = caller.AccountId,
                DeviceId = caller.DeviceId,
                ExpiresAt = now + KeyReplacementClaim.Lifetime
            };

            return (await claims.CreateAsync(created, CancellationToken.None)).Success ? created : null;
        }

        stored.DeviceId = caller.DeviceId;
        stored.ExpiresAt = now + KeyReplacementClaim.Lifetime;

        return (await claims.UpdateAsync(stored, CancellationToken.None)).Success ? stored : null;
    }

    /// <summary>Thrown inside the transaction so it rolls back.</summary>
    private sealed class ChangeNotSavedException : Exception;
}
