using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Data.Relational.Core.Transactions;
using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Keys;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Command.Validators;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Vault;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     Stores the vault key's replacement (UC-59 steps 2–3, FR-VK-19, FR-VK-20) after a full device was removed: both
///     envelopes around the new vault key, every content key the vault keeps wrapped again by it, a successor for each
///     key due, the new vault key sealed to every remaining full device and each successor to the agent devices that held
///     the key it replaces. All of it in one transaction, or none; then every device is told <c>KeysChanged</c>.
/// </summary>
/// <remarks>
///     <para>
///         Only the full device holding the account's key replacement claim stores it, over the vault key version it
///         read: of two replacements only one is stored, and the other is told the version changed. A try whose answer was
///         lost is sent again and answered that it was stored already. A content key made, or a device paired, since the
///         device read them refuses it, and the device reads them again.
///     </para>
///     <para>
///         The keys replaced stay until nothing uses them (step 5): from now on no upload names them, the devices
///         re-encrypt with the successors what they encrypt, and the replacing device retires them. The vault key is no
///         longer due; the content keys are, until each is retired.
///     </para>
///     <para>The server reads none of it, and never logs it (FR-VK-14, NFR-10).</para>
/// </remarks>
public class ReplaceVaultKeyCommandHandler(
    IAsyncReadOnlyRepository<Device, long> devices,
    IAsyncReadOnlyRepository<KeyReplacementClaim, long> claims,
    IAsyncRepository<VaultEnvelope, long> envelopes,
    IAsyncRepository<ContentKey, long> contentKeys,
    IAsyncRepository<DeviceKeyGrant, long> grants,
    IAsyncRepository<PendingKeyReplacement, long> pending,
    IAsyncUnitOfWork unitOfWork,
    ILiveConnections liveConnections,
    TimeProvider clock,
    ILogger<ReplaceVaultKeyCommandHandler> logger)
    : ICommandHandlerAsync<ReplaceVaultKeyCommand, ReplaceVaultKeyCommandOutput>
{
    private static readonly ReplaceVaultKeyCommandValidator s_validator = new();

    public async Task<DataOutput<ReplaceVaultKeyCommandOutput?>> HandleAsync(ReplaceVaultKeyCommand command,
        CancellationToken cancellationToken = default)
    {
        if (command.DeviceKind != DeviceKind.Full)
        {
            MosaicMetrics.AgentDeviceRefused("key-replacement");

            return Failure(VaultMessages.AgentDeviceCannotReplaceKeys);
        }

        var validation = await s_validator.ValidateAsync(command, cancellationToken);

        if (!validation.IsValid)
        {
            return Failure([.. validation.Errors.Select(error => error.ErrorMessage).Distinct()]);
        }

        ReplaceVaultKeyCommandValidator.TryRead(command, out var replacement);

        // Not with the request's token: a replacement that has begun is stored or refused as one unit.
        var caller = await KeyReplacementAccess.CallerAsync(devices, command.AccountId, command.DeviceId,
            CancellationToken.None);

        if (caller is null)
        {
            return Failure(AccountMessages.AccountNotFound);
        }

        var stored = await envelopes.Query().Where(x => x.AccountId == caller.AccountId).ToListAsync(CancellationToken.None);
        var passphrase = stored.FirstOrDefault(x => x.Kind == VaultEnvelopeKind.Passphrase);
        var recovery = stored.FirstOrDefault(x => x.Kind == VaultEnvelopeKind.Recovery);

        if (passphrase is null || recovery is null)
        {
            return Failure(VaultMessages.VaultNotFound);
        }

        if (passphrase.VaultKeyVersion != replacement.VaultKeyVersion)
        {
            // An earlier try of this very replacement, whose answer was lost, stored it.
            if (passphrase.VaultKeyVersion == replacement.VaultKeyVersion + 1
                && passphrase.Holds(replacement.Passphrase.WrappedKey))
            {
                return Replaced(passphrase.VaultKeyVersion, false);
            }

            logger.LogInformation("Refused a vault key's replacement: another replaced it meanwhile");

            return Failure(VaultMessages.VaultKeyVersionChanged);
        }

        var now = clock.GetUtcNow();

        if (!await KeyReplacementAccess.HoldsClaimAsync(claims, caller, now, CancellationToken.None))
        {
            return Failure(VaultMessages.KeyReplacementNotClaimed);
        }

        var due = await pending.Query()
            .Where(x => x.AccountId == caller.AccountId)
            .ToListAsync(CancellationToken.None);
        var vaultKeyDue = due.FirstOrDefault(x => x.ContentKeyId == null);

        if (vaultKeyDue is null)
        {
            return Failure(VaultMessages.VaultKeyNotDue);
        }

        var keys = await contentKeys.Query().Where(x => x.AccountId == caller.AccountId).ToListAsync(CancellationToken.None);
        var remaining = await devices.Query()
            .Include(x => x.KeyGrants).ThenInclude(x => x.ContentKey)
            .Where(x => x.AccountId == caller.AccountId && x.Session.EndedAt == null)
            .ToListAsync(CancellationToken.None);

        var refusal = replacement.Check(keys, due, remaining);

        if (refusal != KeyReplacementRefusal.None)
        {
            logger.LogInformation("Refused a vault key's replacement: {Refusal}", refusal);

            return Failure(refusal switch
            {
                KeyReplacementRefusal.KeysChanged => VaultMessages.ContentKeysChanged,
                KeyReplacementRefusal.KeyNotDue => VaultMessages.ContentKeyNotDue,
                KeyReplacementRefusal.SealInvalid => VaultMessages.SealedKeysInvalid,
                _ => VaultMessages.KeyReplacementInvalid
            });
        }

        return await StoreAsync(command.AccountId, replacement, passphrase, recovery, keys, remaining, vaultKeyDue, now);
    }

    private async Task<DataOutput<ReplaceVaultKeyCommandOutput?>> StoreAsync(Guid accountPublicId,
        VaultKeyReplacement replacement, VaultEnvelope passphrase, VaultEnvelope recovery, List<ContentKey> keys,
        List<Device> remaining, PendingKeyReplacement vaultKeyDue, DateTimeOffset now)
    {
        var version = replacement.VaultKeyVersion + 1;
        var byId = keys.ToDictionary(x => x.PublicId);
        string[] failed = [];

        void Check<T>(DataOutput<T> output)
        {
            if (output.Success)
            {
                return;
            }

            failed = [.. output.Errors];

            throw new ReplacementNotStoredException();
        }

        var saved = await unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            passphrase.ReplaceVaultKey(replacement.Passphrase, version, now);
            recovery.ReplaceVaultKey(replacement.Recovery, version, now);
            Check(await envelopes.UpdateRangeAsync([passphrase, recovery], CancellationToken.None));

            // The keys replaced are marked first, so the personal key's successor is the one personal key kept.
            foreach (var key in replacement.Rewrapped)
            {
                byId[key.PublicId].WrappedKey = key.WrappedKey;
            }

            foreach (var successor in replacement.Successors)
            {
                byId[successor.Replaces!.Value].ReplacedAt = now;
            }

            Check(await contentKeys.UpdateRangeAsync(keys.Where(x => x.IsLive), CancellationToken.None));

            var successors = replacement.Successors.ToDictionary(x => x.Key.PublicId, x =>
            {
                var key = ContentKey.Of(passphrase.AccountId, x.Key);
                key.ReplacesId = byId[x.Replaces!.Value].Id;

                return key;
            });

            if (successors.Count > 0)
            {
                Check(await contentKeys.CreateRangeAsync(successors.Values, CancellationToken.None));
            }

            await SealAsync(replacement, remaining, successors, Check);

            Check(await pending.DeleteAsync(vaultKeyDue, CancellationToken.None));
        }, CancellationToken.None);

        if (!saved.Success)
        {
            // Another replacement, a passphrase change or a new key was stored between the reads and this transaction.
            if (failed.Contains(RelationalErrors.ConcurrencyMessage) || failed.Contains(RelationalErrors.UniqueViolationMessage))
            {
                logger.LogInformation("Refused a vault key's replacement: the keys changed meanwhile");

                return Failure(VaultMessages.VaultKeyVersionChanged);
            }

            logger.LogError("Could not store a vault key's replacement: {Errors}", failed.Length > 0 ? failed : saved.Errors);

            return Failure(VaultMessages.KeyReplacementUnavailable);
        }

        logger.LogInformation("Replaced a vault key: {Rewrapped} content keys wrapped again, {Successors} replaced",
            replacement.Rewrapped.Count(), replacement.Successors.Count());

        await liveConnections.KeysChangedAsync(accountPublicId, version, CancellationToken.None);

        return Replaced(version, true);
    }

    /// <summary>Seals the new vault key to every full device, and each successor to the agent devices that held its key.</summary>
    private async Task SealAsync(VaultKeyReplacement replacement, List<Device> remaining,
        Dictionary<Guid, ContentKey> successors, Action<DataOutput<IEnumerable<DeviceKeyGrant>>> check)
    {
        var byDevice = remaining.ToDictionary(x => x.PublicId);
        List<DeviceKeyGrant> changed = [];
        List<DeviceKeyGrant> added = [];

        foreach (var seal in replacement.Seals)
        {
            var device = byDevice[seal.DeviceId];

            if (seal.ContentKeyId is null)
            {
                var held = device.KeyGrants.FirstOrDefault(x => x.Kind == DeviceKeyGrantKind.VaultKey);

                if (held is not null)
                {
                    held.SealedKey = seal.Sealed;
                    changed.Add(held);

                    continue;
                }

                added.Add(new DeviceKeyGrant { DeviceId = device.Id, Kind = DeviceKeyGrantKind.VaultKey, SealedKey = seal.Sealed });

                continue;
            }

            added.Add(new DeviceKeyGrant
            {
                DeviceId = device.Id,
                Kind = DeviceKeyGrantKind.ContentKey,
                ContentKey = successors[seal.ContentKeyId.Value],
                ContentKeyId = successors[seal.ContentKeyId.Value].Id,
                SealedKey = seal.Sealed
            });
        }

        if (changed.Count > 0)
        {
            check(await grants.UpdateRangeAsync(changed, CancellationToken.None));
        }

        if (added.Count > 0)
        {
            var created = await grants.CreateRangeAsync(added, CancellationToken.None);

            check(created.Success
                ? DataOutput<IEnumerable<DeviceKeyGrant>>.New.WithData(added)
                : DataOutput<IEnumerable<DeviceKeyGrant>>.New.WithErrors(created.Errors));
        }
    }

    private static DataOutput<ReplaceVaultKeyCommandOutput?> Replaced(int version, bool now) =>
        DataOutput<ReplaceVaultKeyCommandOutput?>.New
            .WithData(new ReplaceVaultKeyCommandOutput { VaultKeyVersion = version })
            .WithMessage(now ? VaultMessages.VaultKeyReplaced : VaultMessages.VaultKeyAlreadyReplaced);

    private static DataOutput<ReplaceVaultKeyCommandOutput?> Failure(params string[] errors) =>
        DataOutput<ReplaceVaultKeyCommandOutput?>.New.WithErrors(errors);

    /// <summary>Thrown inside the transaction so it rolls back.</summary>
    private sealed class ReplacementNotStoredException : Exception;
}
