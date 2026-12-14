using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Keys;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Command.Validators;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     Seals keys to one remaining device of the account during a key replacement (UC-59 step 3, FR-VK-18, FR-VK-19): the
///     vault key to a full device, or to an agent device the successors of the project keys it held. A key sealed to it
///     already is sealed again with the bytes sent; then the account's devices are told <c>KeysChanged</c>.
/// </summary>
/// <remarks>
///     Only the full device holding the replacement's claim seals keys. A device that is not one of the account's devices
///     signed in, a removed or former one included, is not found, whichever it is. A content key goes only to an agent
///     device that held the key it replaces. The server cannot open what it stores, and never logs it (NFR-10).
/// </remarks>
public class SealKeysCommandHandler(
    IAsyncReadOnlyRepository<Device, long> devices,
    IAsyncReadOnlyRepository<KeyReplacementClaim, long> claims,
    IAsyncReadOnlyRepository<ContentKey, long> contentKeys,
    IAsyncReadOnlyRepository<VaultEnvelope, long> envelopes,
    IAsyncRepository<DeviceKeyGrant, long> grants,
    ILiveConnections liveConnections,
    TimeProvider clock,
    ILogger<SealKeysCommandHandler> logger)
    : ICommandHandlerAsync<SealKeysCommand, SealKeysCommandOutput>
{
    private static readonly SealKeysCommandValidator s_validator = new();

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

        if (!await KeyReplacementAccess.HoldsClaimAsync(claims, caller, clock.GetUtcNow(), CancellationToken.None))
        {
            return Failure(VaultMessages.KeyReplacementNotClaimed);
        }

        var target = await devices.Query()
            .Include(x => x.KeyGrants).ThenInclude(x => x.ContentKey)
            .FirstOrDefaultAsync(x => x.PublicId == command.TargetDeviceId && x.AccountId == caller.AccountId
                                                                          && x.Session.EndedAt == null,
                CancellationToken.None);

        if (target is null)
        {
            logger.LogInformation("Refused to seal keys: the account has no such device signed in");

            return Failure(DeviceMessages.DeviceNotFound);
        }

        var ids = keys.Where(x => x.ContentKeyId is not null).Select(x => x.ContentKeyId!.Value).ToList();
        var successors = await contentKeys.Query()
            .Include(x => x.Replaces)
            .Where(x => x.AccountId == caller.AccountId && ids.Contains(x.PublicId) && x.RetiredAt == null
                        && x.ReplacedAt == null && x.ReplacesId != null)
            .ToListAsync(CancellationToken.None);

        if (!keys.All(key => Fits(target, key.ContentKeyId, successors)))
        {
            logger.LogInformation("Refused to seal keys: a key is not one the device may hold");

            return Failure(VaultMessages.SealedKeysInvalid);
        }

        var sealedTo = await grants.Query().Where(x => x.DeviceId == target.Id).ToListAsync(CancellationToken.None);
        List<DeviceKeyGrant> changed = [];
        List<DeviceKeyGrant> added = [];

        foreach (var key in keys)
        {
            var successor = successors.FirstOrDefault(x => x.PublicId == key.ContentKeyId);
            var held = sealedTo.FirstOrDefault(x => key.ContentKeyId is null
                ? x.Kind == DeviceKeyGrantKind.VaultKey
                : x.ContentKeyId == successor!.Id);

            if (held is not null)
            {
                held.SealedKey = key.Sealed;
                changed.Add(held);
            }
            else
            {
                added.Add(new DeviceKeyGrant
                {
                    DeviceId = target.Id,
                    Kind = key.ContentKeyId is null ? DeviceKeyGrantKind.VaultKey : DeviceKeyGrantKind.ContentKey,
                    ContentKeyId = successor?.Id,
                    SealedKey = key.Sealed
                });
            }
        }

        var saved = changed.Count > 0 ? (await grants.UpdateRangeAsync(changed, CancellationToken.None)).Errors : [];

        if (saved.Count == 0 && added.Count > 0)
        {
            saved = (await grants.CreateRangeAsync(added, CancellationToken.None)).Errors;
        }

        if (saved.Count > 0)
        {
            logger.LogError("Could not seal keys to a device: {Errors}", saved);

            return Failure(VaultMessages.KeyReplacementUnavailable);
        }

        logger.LogInformation("Sealed {Keys} keys to a {Kind} device", keys.Count, target.Kind);

        var version = await envelopes.Query().Where(x => x.AccountId == caller.AccountId)
            .Select(x => (int?)x.VaultKeyVersion).MaxAsync(CancellationToken.None) ?? 0;
        await liveConnections.KeysChangedAsync(command.AccountId, version, CancellationToken.None);

        return DataOutput<SealKeysCommandOutput?>.New
            .WithData(new SealKeysCommandOutput { DeviceId = target.PublicId, Sealed = keys.Count })
            .WithMessage(VaultMessages.KeysSealed);
    }

    /// <summary>
    ///     Whether <paramref name="target" /> may hold the key: the vault key, for a full device; a successor, for an agent
    ///     device that held the key it replaces.
    /// </summary>
    private static bool Fits(Device target, Guid? contentKeyId, List<ContentKey> successors)
    {
        if (contentKeyId is null)
        {
            return target.Kind == DeviceKind.Full;
        }

        var successor = successors.FirstOrDefault(x => x.PublicId == contentKeyId);

        return target.Kind == DeviceKind.Agent && successor is not null
                                               && target.KeyGrants.Any(grant =>
                                                   grant.Kind == DeviceKeyGrantKind.ContentKey
                                                   && grant.ContentKeyId == successor.ReplacesId);
    }

    private static DataOutput<SealKeysCommandOutput?> Failure(params string[] errors) =>
        DataOutput<SealKeysCommandOutput?>.New.WithErrors(errors);
}
