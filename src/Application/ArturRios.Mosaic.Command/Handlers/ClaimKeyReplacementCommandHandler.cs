using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Keys;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     Claims, renews or releases the vault's key replacement for the calling full device (UC-59, FR-VK-21): one device
///     replaces the vault's keys at a time, even with two full devices online. A claim holds for
///     <see cref="KeyReplacementClaim.Lifetime" />, which the holder renews while it works; a device that disappears lets
///     it expire, and another full device may then claim it. Every other device sees who holds it with the device list.
/// </summary>
/// <remarks>
///     Two devices claiming at once are kept apart by the claim's unique account index (the first claim) and its expiry as
///     a concurrency token (taking over an expired one): the second reads the first's claim again and is refused.
/// </remarks>
public class ClaimKeyReplacementCommandHandler(
    IAsyncReadOnlyRepository<Device, long> devices,
    IAsyncRepository<KeyReplacementClaim, long> claims,
    TimeProvider clock,
    ILogger<ClaimKeyReplacementCommandHandler> logger)
    : ICommandHandlerAsync<ClaimKeyReplacementCommand, ClaimKeyReplacementCommandOutput>
{
    /// <summary>How many times a claim is saved while another device's claim keeps changing it.</summary>
    public const int SaveAttempts = 3;

    public async Task<DataOutput<ClaimKeyReplacementCommandOutput?>> HandleAsync(ClaimKeyReplacementCommand command,
        CancellationToken cancellationToken = default)
    {
        if (command.DeviceKind != DeviceKind.Full)
        {
            MosaicMetrics.AgentDeviceRefused("key-replacement");

            return Failure(VaultMessages.AgentDeviceCannotReplaceKeys);
        }

        var caller = await KeyReplacementAccess.CallerAsync(devices, command.AccountId, command.DeviceId,
            CancellationToken.None);

        if (caller is null)
        {
            return Failure(AccountMessages.AccountNotFound);
        }

        for (var attempt = 1; attempt <= SaveAttempts; attempt++)
        {
            var now = clock.GetUtcNow();
            var claim = await claims.Query()
                .Include(x => x.Device)
                .FirstOrDefaultAsync(x => x.AccountId == caller.AccountId, CancellationToken.None);

            if (command.Release)
            {
                return await ReleaseAsync(claim, caller);
            }

            var device = await devices.Query().FirstAsync(x => x.Id == caller.DeviceId, CancellationToken.None);

            if (claim is not null && !claim.GiveTo(device, now))
            {
                logger.LogInformation("Refused a key replacement's claim: another device holds it");

                return DataOutput<ClaimKeyReplacementCommandOutput?>.New
                    .WithData(Of(claim))
                    .WithError(VaultMessages.KeyReplacementHeldElsewhere);
            }

            var creating = claim is null;
            claim ??= new KeyReplacementClaim { AccountId = caller.AccountId };
            claim.GiveTo(device, now);
            var answer = Of(claim);
            var saved = creating
                ? (await claims.CreateAsync(claim, CancellationToken.None)).Errors
                : (await claims.UpdateAsync(claim, CancellationToken.None)).Errors;

            if (saved.Count == 0)
            {
                logger.LogInformation("A device holds the key replacement's claim");

                return DataOutput<ClaimKeyReplacementCommandOutput?>.New.WithData(answer)
                    .WithMessage(VaultMessages.KeyReplacementClaimed);
            }

            if (!saved.Contains(RelationalErrors.ConcurrencyMessage)
                && !saved.Contains(RelationalErrors.UniqueViolationMessage))
            {
                logger.LogError("Could not save a key replacement's claim: {Errors}", saved);

                return Failure(VaultMessages.KeyReplacementUnavailable);
            }

            logger.LogWarning("Another device claimed the key replacement meanwhile; reading it again");
        }

        return Failure(VaultMessages.KeyReplacementUnavailable);
    }

    private async Task<DataOutput<ClaimKeyReplacementCommandOutput?>> ReleaseAsync(KeyReplacementClaim? claim,
        KeyReplacementCaller caller)
    {
        if (claim is not null && claim.DeviceId == caller.DeviceId)
        {
            var deleted = await claims.DeleteAsync(claim, CancellationToken.None);

            if (!deleted.Success && !deleted.Errors.Contains(RelationalErrors.ConcurrencyMessage))
            {
                logger.LogError("Could not release a key replacement's claim: {Errors}", deleted.Errors);

                return Failure(VaultMessages.KeyReplacementUnavailable);
            }
        }

        return DataOutput<ClaimKeyReplacementCommandOutput?>.New.WithData(new ClaimKeyReplacementCommandOutput())
            .WithMessage(VaultMessages.KeyReplacementReleased);
    }

    private static ClaimKeyReplacementCommandOutput Of(KeyReplacementClaim claim) => new()
    {
        DeviceId = claim.Device.PublicId,
        DeviceName = claim.Device.Name,
        ExpiresAt = claim.ExpiresAt
    };

    private static DataOutput<ClaimKeyReplacementCommandOutput?> Failure(string error) =>
        DataOutput<ClaimKeyReplacementCommandOutput?>.New.WithError(error);
}
