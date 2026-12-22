using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Transactions;
using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Keys;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Devices;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     Takes a project from an agent device (UC-60 step 3, FR-DV-06): the key of it sealed to the device is deleted, with
///     those of the keys it replaced, and the key is recorded as due to be replaced (UC-59), so a full device gives the
///     project a new key sealed only to the devices that keep it. Then the account's devices are told <c>KeysChanged</c>.
/// </summary>
/// <remarks>
///     <para>
///         From then on the server sends the device none of the project's items and refuses its uploads to it, as it holds
///         an agent device to the keys granted to it (FR-SY-22). The device finds the project gone at its next sync and
///         forgets it.
///     </para>
///     <para>
///         Only a full device takes a project, from an agent device of its account signed in: a full device holds every
///         project. An agent device keeps at least one project (UC-60 AF-01), which the app answers by offering to remove it
///         instead. The key must be the project's current one: a key replaced meanwhile is refused, and the device reads its
///         projects again. A project already taken answers so, and nothing changes.
///     </para>
///     <para>
///         It is saved under the replacement's claim for that moment (<see cref="KeyReplacementLock" />), so it never races a
///         key replacement: no successor is sealed to the device after it, and none is left without it. While another
///         device holds the claim, nothing changes.
///     </para>
/// </remarks>
public class TakeProjectCommandHandler(
    IAsyncReadOnlyRepository<Device, long> devices,
    IAsyncRepository<KeyReplacementClaim, long> claims,
    IAsyncReadOnlyRepository<ContentKey, long> contentKeys,
    IAsyncReadOnlyRepository<VaultEnvelope, long> envelopes,
    IAsyncRepository<DeviceKeyGrant, long> grants,
    IAsyncRepository<PendingKeyReplacement, long> pending,
    IAsyncUnitOfWork unitOfWork,
    ILiveConnections liveConnections,
    TimeProvider clock,
    ILogger<TakeProjectCommandHandler> logger)
    : ICommandHandlerAsync<TakeProjectCommand, TakeProjectCommandOutput>
{
    public async Task<DataOutput<TakeProjectCommandOutput?>> HandleAsync(TakeProjectCommand command,
        CancellationToken cancellationToken = default)
    {
        if (command.DeviceKind != DeviceKind.Full)
        {
            MosaicMetrics.AgentDeviceRefused("project-change");

            return Failure(DeviceMessages.AgentDeviceCannotChangeProjects);
        }

        // Not with the request's token: a change that has begun is saved or refused as one unit.
        var caller = await KeyReplacementAccess.CallerAsync(devices, command.AccountId, command.DeviceId,
            CancellationToken.None);

        if (caller is null)
        {
            return Failure(AccountMessages.AccountNotFound);
        }

        var target = await devices.Query()
            .FirstOrDefaultAsync(x => x.PublicId == command.TargetDeviceId && x.AccountId == caller.AccountId
                                                                          && x.Session.EndedAt == null,
                CancellationToken.None);

        if (target is null)
        {
            logger.LogInformation("Refused to take a project: the account has no such device signed in");

            return Failure(DeviceMessages.DeviceNotFound);
        }

        if (target.Kind != DeviceKind.Agent)
        {
            return Failure(DeviceMessages.FullDeviceHasNoProjects);
        }

        var key = Guid.TryParseExact(command.KeyId, "D", out var keyId)
            ? await contentKeys.Query().FirstOrDefaultAsync(
                x => x.AccountId == caller.AccountId && x.PublicId == keyId && x.RetiredAt == null, CancellationToken.None)
            : null;

        if (key is null)
        {
            return Failure(VaultMessages.ContentKeyNotFound);
        }

        var held = await grants.Query()
            .Where(x => x.DeviceId == target.Id && x.ContentKeyId != null)
            .Select(x => x.ContentKeyId!.Value)
            .ToListAsync(CancellationToken.None);

        if (!held.Contains(key.Id))
        {
            return await TakenAsync(caller, target, key, false);
        }

        if (!key.IsCurrent)
        {
            return Failure(DeviceMessages.ProjectKeyReplaced);
        }

        var lineage = await LineageAsync(caller, key);
        var others = held.Where(id => !lineage.Contains(id)).ToList();

        // Its other projects: the keys it holds that are current, the ones of this project's lineage aside.
        if (!await contentKeys.Query().AnyAsync(x => others.Contains(x.Id) && x.RetiredAt == null && x.ReplacedAt == null,
                CancellationToken.None))
        {
            logger.LogInformation("Refused to take an agent device's last project");

            return Failure(DeviceMessages.AgentLastProject);
        }

        var now = clock.GetUtcNow();
        var (outcome, errors) = await KeyReplacementLock.RunAsync(claims, unitOfWork, caller, now,
            () => TakeAsync(caller, target, key, lineage, now));

        switch (outcome)
        {
            case KeyReplacementLockOutcome.HeldElsewhere:
                logger.LogInformation("Refused to take a project: another device is replacing the vault's keys");

                return Failure(VaultMessages.KeyReplacementHeldElsewhere);
            case KeyReplacementLockOutcome.Failed when errors.Contains(DeviceMessages.ProjectKeyReplaced):
                return Failure(DeviceMessages.ProjectKeyReplaced);
            case KeyReplacementLockOutcome.Failed:
                logger.LogError("Could not take a project from an agent device: {Errors}", errors);

                return Failure(DeviceMessages.ProjectsUnavailable);
        }

        logger.LogInformation("Took a project from an agent device");

        var version = await envelopes.Query().Where(x => x.AccountId == caller.AccountId)
            .Select(x => (int?)x.VaultKeyVersion).MaxAsync(CancellationToken.None) ?? 0;
        await liveConnections.KeysChangedAsync(command.AccountId, version, CancellationToken.None);

        return await TakenAsync(caller, target, key, true);
    }

    /// <summary>The internal keys of <paramref name="key" /> and of every key it replaced, still kept.</summary>
    private async Task<HashSet<long>> LineageAsync(KeyReplacementCaller caller, ContentKey key)
    {
        var lineage = new HashSet<long> { key.Id };
        var replaced = key.ReplacesId;

        while (replaced is { } id && lineage.Add(id))
        {
            replaced = await contentKeys.Query()
                .Where(x => x.Id == id && x.AccountId == caller.AccountId)
                .Select(x => x.ReplacesId)
                .FirstOrDefaultAsync(CancellationToken.None);
        }

        return lineage;
    }

    /// <summary>
    ///     Under the claim: the key read again, still current, its grants and those of the keys it replaced deleted from the
    ///     device, and the key recorded as due unless it is already; answers the errors that roll it back.
    /// </summary>
    private async Task<IReadOnlyList<string>> TakeAsync(KeyReplacementCaller caller, Device target, ContentKey key,
        HashSet<long> lineage, DateTimeOffset now)
    {
        var current = await contentKeys.Query()
            .AnyAsync(x => x.Id == key.Id && x.RetiredAt == null && x.ReplacedAt == null, CancellationToken.None);

        if (!current)
        {
            return [DeviceMessages.ProjectKeyReplaced];
        }

        var held = await grants.Query()
            .Where(x => x.DeviceId == target.Id && x.ContentKeyId != null && lineage.Contains(x.ContentKeyId.Value))
            .Select(x => x.Id)
            .ToListAsync(CancellationToken.None);

        if (held.Count > 0 && (await grants.DeleteRangeAsync(held, CancellationToken.None)).Errors is { Count: > 0 } deleted)
        {
            return deleted;
        }

        var due = await pending.Query()
            .AnyAsync(x => x.AccountId == caller.AccountId && x.ContentKeyId == key.Id, CancellationToken.None);

        if (!due)
        {
            var recorded = await pending.CreateAsync(
                new PendingKeyReplacement { AccountId = caller.AccountId, ContentKeyId = key.Id, DueSince = now },
                CancellationToken.None);

            if (!recorded.Success)
            {
                return [.. recorded.Errors];
            }
        }

        return [];
    }

    private async Task<DataOutput<TakeProjectCommandOutput?>> TakenAsync(KeyReplacementCaller caller, Device target,
        ContentKey key, bool now)
    {
        var due = await pending.Query()
            .Include(x => x.ContentKey)
            .Where(x => x.AccountId == caller.AccountId)
            .ToListAsync(CancellationToken.None);

        return DataOutput<TakeProjectCommandOutput?>.New
            .WithData(new TakeProjectCommandOutput
            {
                DeviceId = target.PublicId,
                KeyId = key.PublicId,
                Removed = now,
                KeyReplacement = KeyReplacementOutput.Of(due)
            })
            .WithMessage(now ? DeviceMessages.ProjectTakenAway : DeviceMessages.ProjectAlreadyTakenAway);
    }

    private static DataOutput<TakeProjectCommandOutput?> Failure(string error) =>
        DataOutput<TakeProjectCommandOutput?>.New.WithError(error);
}
