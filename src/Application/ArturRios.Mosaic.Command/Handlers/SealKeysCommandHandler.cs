using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Transactions;
using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Keys;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Command.Validators;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Pairings;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     Seals keys to one device of the account (FR-VK-18): during a key replacement (UC-59 step 3, FR-VK-19), the vault key
///     to a full device, or to an agent device the successors of the project keys it held; and, at any time, the current
///     content keys of projects an agent device is given (UC-60 step 2, FR-DV-06). A key sealed to it already is sealed again
///     with the bytes sent; then the account's devices are told <c>KeysChanged</c>.
/// </summary>
/// <remarks>
///     <para>
///         Only the full device holding the replacement's claim seals the vault key or a successor. Giving an agent device a
///         project needs no claim: it is saved under the claim for that moment (<see cref="KeyReplacementLock" />), so it
///         never races a replacement, and is refused while another device holds it. A device that is not one of the
///         account's devices signed in, a removed or former one included, is not found, whichever it is. A content key goes
///         only to an agent device: a successor to one that held the key it replaces, or a project's current key, never the
///         personal key or a key replaced or retired. The server cannot open what it stores, and never logs it (NFR-10).
///     </para>
///     <para>
///         The agent device then receives the project's items, those older than its feed's cursor included: it reads the
///         feed from its start again when it finds the new key (UC-60), which the server serves it as it does any feed.
///     </para>
/// </remarks>
public class SealKeysCommandHandler(
    IAsyncReadOnlyRepository<Device, long> devices,
    IAsyncRepository<KeyReplacementClaim, long> claims,
    IAsyncReadOnlyRepository<ContentKey, long> contentKeys,
    IAsyncReadOnlyRepository<VaultEnvelope, long> envelopes,
    IAsyncRepository<DeviceKeyGrant, long> grants,
    IAsyncUnitOfWork unitOfWork,
    ILiveConnections liveConnections,
    TimeProvider clock,
    ILogger<SealKeysCommandHandler> logger)
    : ICommandHandlerAsync<SealKeysCommand, SealKeysCommandOutput>
{
    private static readonly SealKeysCommandValidator s_validator = new();

    /// <summary>What a key sealed to the device is to it.</summary>
    private enum SealKind
    {
        /// <summary>Not one the device may hold.</summary>
        Invalid,

        /// <summary>The vault key, to a full device, in a key replacement.</summary>
        VaultKey,

        /// <summary>The successor of a project key the agent device held, in a key replacement.</summary>
        Successor,

        /// <summary>A project's current key, which gives the agent device that project (UC-60).</summary>
        Project
    }

    public async Task<DataOutput<SealKeysCommandOutput?>> HandleAsync(SealKeysCommand command,
        CancellationToken cancellationToken = default)
    {
        if (command.DeviceKind != DeviceKind.Full)
        {
            MosaicMetrics.AgentDeviceRefused("key-sealing");

            return Failure(VaultMessages.AgentDeviceCannotReplaceKeys);
        }

        var validation = await s_validator.ValidateAsync(command, cancellationToken);

        if (!validation.IsValid)
        {
            return Failure([.. validation.Errors.Select(error => error.ErrorMessage).Distinct()]);
        }

        SealKeysCommandValidator.TryRead(command, out var keys);

        // Not with the request's token: keys that are being sealed are sealed, even if the device stops waiting.
        var caller = await KeyReplacementAccess.CallerAsync(devices, command.AccountId, command.DeviceId,
            CancellationToken.None);

        if (caller is null)
        {
            return Failure(AccountMessages.AccountNotFound);
        }

        var target = await TargetAsync(caller, command.TargetDeviceId);

        if (target is null)
        {
            logger.LogInformation("Refused to seal keys: the account has no such device signed in");

            return Failure(DeviceMessages.DeviceNotFound);
        }

        var named = await NamedKeysAsync(caller, keys);
        var kinds = keys.Select(key => KindOf(target, key.ContentKeyId, named)).ToList();

        if (kinds.Contains(SealKind.Invalid))
        {
            logger.LogInformation("Refused to seal keys: a key is not one the device may hold");

            return Failure(target.Kind == DeviceKind.Full && keys.Any(x => x.ContentKeyId is not null)
                ? DeviceMessages.FullDeviceHasNoProjects
                : VaultMessages.SealedKeysInvalid);
        }

        var now = clock.GetUtcNow();
        var holdsClaim = await KeyReplacementAccess.HoldsClaimAsync(claims, caller, now, CancellationToken.None);

        if (!kinds.All(kind => kind == SealKind.Project) && !holdsClaim)
        {
            return Failure(VaultMessages.KeyReplacementNotClaimed);
        }

        var (outcome, errors) = await KeyReplacementLock.RunAsync(claims, unitOfWork, caller, now,
            () => SealAsync(caller, target.Id, keys));

        if (outcome == KeyReplacementLockOutcome.HeldElsewhere)
        {
            logger.LogInformation("Refused to give a device projects: another device is replacing the vault's keys");

            return Failure(VaultMessages.KeyReplacementHeldElsewhere);
        }

        if (outcome == KeyReplacementLockOutcome.Failed)
        {
            if (errors.Contains(DeviceMessages.ProjectKeyReplaced))
            {
                return Failure(VaultMessages.SealedKeysInvalid);
            }

            logger.LogError("Could not seal keys to a device: {Errors}", errors);

            return Failure(kinds.All(kind => kind == SealKind.Project)
                ? DeviceMessages.ProjectsUnavailable
                : VaultMessages.KeyReplacementUnavailable);
        }

        logger.LogInformation("Sealed {Keys} keys to a {Kind} device", keys.Count, target.Kind);

        var version = await envelopes.Query().Where(x => x.AccountId == caller.AccountId)
            .Select(x => (int?)x.VaultKeyVersion).MaxAsync(CancellationToken.None) ?? 0;
        await liveConnections.KeysChangedAsync(command.AccountId, version, CancellationToken.None);

        return DataOutput<SealKeysCommandOutput?>.New
            .WithData(new SealKeysCommandOutput { DeviceId = target.PublicId, Sealed = keys.Count })
            .WithMessage(kinds.All(kind => kind == SealKind.Project) ? DeviceMessages.ProjectsAdded : VaultMessages.KeysSealed);
    }

    /// <summary>The account's device signed in that the keys are sealed to, with the keys it holds; null when none is.</summary>
    private Task<Device?> TargetAsync(KeyReplacementCaller caller, Guid targetId) =>
        devices.Query()
            .Include(x => x.KeyGrants).ThenInclude(x => x.ContentKey)
            .FirstOrDefaultAsync(x => x.PublicId == targetId && x.AccountId == caller.AccountId
                                                             && x.Session.EndedAt == null, CancellationToken.None);

    /// <summary>The current content keys of the account among those <paramref name="keys" /> name.</summary>
    private Task<List<ContentKey>> NamedKeysAsync(KeyReplacementCaller caller, List<SealedKey> keys)
    {
        var ids = keys.Where(x => x.ContentKeyId is not null).Select(x => x.ContentKeyId!.Value).ToList();

        return contentKeys.Query()
            .Where(x => x.AccountId == caller.AccountId && ids.Contains(x.PublicId) && x.RetiredAt == null
                        && x.ReplacedAt == null)
            .ToListAsync(CancellationToken.None);
    }

    /// <summary>
    ///     What the key <paramref name="contentKeyId" /> is to <paramref name="target" />: the vault key, for a full device; a
    ///     successor of a key it held, or a project's current key, for an agent device; invalid otherwise.
    /// </summary>
    private static SealKind KindOf(Device target, Guid? contentKeyId, List<ContentKey> named)
    {
        if (contentKeyId is null)
        {
            return target.Kind == DeviceKind.Full ? SealKind.VaultKey : SealKind.Invalid;
        }

        var key = named.FirstOrDefault(x => x.PublicId == contentKeyId);

        if (target.Kind != DeviceKind.Agent || key is null)
        {
            return SealKind.Invalid;
        }

        if (key.ReplacesId is not null && target.KeyGrants.Any(grant =>
                grant.Kind == DeviceKeyGrantKind.ContentKey && grant.ContentKeyId == key.ReplacesId))
        {
            return SealKind.Successor;
        }

        return key.Kind == ContentKeyKind.Project ? SealKind.Project : SealKind.Invalid;
    }

    /// <summary>
    ///     Seals <paramref name="keys" /> to the device <paramref name="targetId" />, under the claim: each content key read
    ///     again there, so one replaced since it was read is refused; answers the errors that roll it back.
    /// </summary>
    private async Task<IReadOnlyList<string>> SealAsync(KeyReplacementCaller caller, long targetId, List<SealedKey> keys)
    {
        var ids = keys.Where(x => x.ContentKeyId is not null).Select(x => x.ContentKeyId!.Value).ToList();
        var current = await contentKeys.Query()
            .Where(x => x.AccountId == caller.AccountId && ids.Contains(x.PublicId) && x.RetiredAt == null
                        && x.ReplacedAt == null)
            .Select(x => new { x.Id, x.PublicId })
            .ToListAsync(CancellationToken.None);

        if (current.Count != ids.Count)
        {
            return [DeviceMessages.ProjectKeyReplaced];
        }

        var sealedTo = await grants.Query().Where(x => x.DeviceId == targetId).ToListAsync(CancellationToken.None);
        List<DeviceKeyGrant> changed = [];
        List<DeviceKeyGrant> added = [];

        foreach (var key in keys)
        {
            var contentKeyId = current.FirstOrDefault(x => x.PublicId == key.ContentKeyId)?.Id;
            var held = sealedTo.FirstOrDefault(x => key.ContentKeyId is null
                ? x.Kind == DeviceKeyGrantKind.VaultKey
                : x.ContentKeyId == contentKeyId);

            if (held is not null)
            {
                held.SealedKey = key.Sealed;
                changed.Add(held);
            }
            else
            {
                added.Add(new DeviceKeyGrant
                {
                    DeviceId = targetId,
                    Kind = key.ContentKeyId is null ? DeviceKeyGrantKind.VaultKey : DeviceKeyGrantKind.ContentKey,
                    ContentKeyId = contentKeyId,
                    SealedKey = key.Sealed
                });
            }
        }

        if (changed.Count > 0 && (await grants.UpdateRangeAsync(changed, CancellationToken.None)).Errors is { Count: > 0 } updateErrors)
        {
            return updateErrors;
        }

        if (added.Count > 0 && (await grants.CreateRangeAsync(added, CancellationToken.None)).Errors is { Count: > 0 } createErrors)
        {
            return createErrors;
        }

        return [];
    }

    private static DataOutput<SealKeysCommandOutput?> Failure(params string[] errors) =>
        DataOutput<SealKeysCommandOutput?>.New.WithErrors(errors);
}
