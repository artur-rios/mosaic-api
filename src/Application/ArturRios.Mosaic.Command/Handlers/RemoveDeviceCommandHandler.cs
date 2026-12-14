using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Devices;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     Removes another device of the calling device's account (UC-14 steps 2–3, FR-DV-02, FR-DV-03): ends its session, so
///     its access token and its renewal token stop working at once, revokes the keys sealed to it, records the keys it
///     held as due to be replaced (step 4, FR-VK-19, FR-VK-20), then tells it <c>DeviceSignedOut</c> on its live
///     connections and closes them.
/// </summary>
/// <remarks>
///     <para>
///         Only the account's full devices may remove devices (System Requirements Document §7): an agent device is
///         refused (AF-04). A device cannot remove itself through this endpoint (AF-01): the app offers to sign it out
///         instead, which ends the session the same way and removes its secrets at once. A device of another account, or
///         none, is not found (AF-02), whichever it is, so the answer says nothing about which devices exist.
///     </para>
///     <para>
///         Removing is idempotent: a device whose session has already ended (removed by another device meanwhile, signed
///         out, or found ended at renewal) reads as removed and nothing more changes; the answer names the keys due all
///         the same. A renewal can change the session between the read and the write; the write then fails on the
///         session's concurrency tokens (its renewal token's hash and its end), and the device is read again and removed
///         anew, up to <see cref="SaveAttempts" /> times. A renewal that read the session before the removal cannot be
///         saved after it, so a removed session never comes back. Two removals recording the same key due at once fail
///         the second on the key's unique index, which is retried the same way.
///     </para>
///     <para>
///         Removals are counted per account (NFR-08), so a stolen access token cannot sign every device out in a loop or
///         probe for devices. The live connections are told only once the removal is saved; a connection that cannot be
///         told is refused at its next request. Nothing secret is logged (NFR-10).
///     </para>
/// </remarks>
public class RemoveDeviceCommandHandler(
    IAsyncRepository<Device, long> devices,
    IAsyncReadOnlyRepository<VaultEnvelope, long> envelopes,
    ILiveConnections liveConnections,
    ITargetRateLimiter limiter,
    TimeProvider clock,
    ILogger<RemoveDeviceCommandHandler> logger)
    : ICommandHandlerAsync<RemoveDeviceCommand, RemoveDeviceCommandOutput>
{
    /// <summary>The rate limiter's scope for device removals, counted per account (NFR-08).</summary>
    public const string RateLimitScope = "device-removal";

    /// <summary>How many times the removal is saved while concurrent writes keep changing the device.</summary>
    public const int SaveAttempts = 3;

    public async Task<DataOutput<RemoveDeviceCommandOutput?>> HandleAsync(RemoveDeviceCommand command,
        CancellationToken cancellationToken = default)
    {
        if (command.DeviceKind != DeviceKind.Full)
        {
            MosaicMetrics.AgentDeviceRefused("device-removal");

            return Failure(DeviceMessages.AgentDeviceCannotRemove);
        }

        if (command.RemovedDeviceId == command.DeviceId)
        {
            return Failure(DeviceMessages.CurrentDeviceCannotBeRemoved);
        }

        if (!limiter.TryAcquire(RateLimitScope, command.AccountId.ToString()))
        {
            logger.LogWarning("Refused a device removal: the account spent its budget");

            return RateLimitedOutput.Refuse<RemoveDeviceCommandOutput?>(IdentityMessages.TooManyAttempts,
                limiter.Window);
        }

        for (var attempt = 1; attempt <= SaveAttempts; attempt++)
        {
            // Not with the request's token: a removal that has begun is saved or refused as one unit.
            var device = await devices.Query()
                .Include(x => x.Session)
                .Include(x => x.KeyGrants).ThenInclude(x => x.ContentKey)
                .Include(x => x.Account).ThenInclude(x => x.PendingKeyReplacements).ThenInclude(x => x.ContentKey)
                .Include(x => x.Account).ThenInclude(x => x.ContentKeys.Where(key => key.RetiredAt == null))
                .FirstOrDefaultAsync(x => x.PublicId == command.RemovedDeviceId
                                          && x.Account.PublicId == command.AccountId, CancellationToken.None);

            if (device is null)
            {
                logger.LogInformation("Refused a device removal: the account has no such device");

                return Failure(DeviceMessages.DeviceNotFound);
            }

            var vaultExists = await envelopes.Query()
                .AnyAsync(x => x.AccountId == device.AccountId, CancellationToken.None);

            // A full device could open every content key the vault keeps (UC-59): each is due with the vault key.
            if (!device.Remove(clock.GetUtcNow(), vaultExists, device.Account.ContentKeys))
            {
                logger.LogInformation("A device was removed whose session had already ended");

                return Removed(device);
            }

            var saved = await devices.UpdateAsync(device, CancellationToken.None);

            if (saved.Success)
            {
                logger.LogInformation("Removed a {Kind} {Platform} {Client} device", device.Kind, device.Platform,
                    device.Client);

                await liveConnections.SignOutDeviceAsync(command.AccountId, device.PublicId, CancellationToken.None);

                return Removed(device);
            }

            if (!saved.Errors.Contains(RelationalErrors.ConcurrencyMessage)
                && !saved.Errors.Contains(RelationalErrors.UniqueViolationMessage))
            {
                logger.LogError("Could not save a device's removal: {Errors}", saved.Errors);

                return Failure(DeviceMessages.RemovalUnavailable);
            }

            logger.LogWarning("A device changed while it was being removed; reading it again");
        }

        logger.LogError("Could not remove a device: it kept changing while it was being removed");

        return Failure(DeviceMessages.RemovalUnavailable);
    }

    private static DataOutput<RemoveDeviceCommandOutput?> Removed(Device device) =>
        DataOutput<RemoveDeviceCommandOutput?>.New
            .WithData(new RemoveDeviceCommandOutput
            {
                DeviceId = device.PublicId,
                KeyReplacement = KeyReplacementOutput.Of(device.Account.PendingKeyReplacements)
            })
            .WithMessage(DeviceMessages.DeviceRemoved);

    private static DataOutput<RemoveDeviceCommandOutput?> Failure(string error) =>
        DataOutput<RemoveDeviceCommandOutput?>.New.WithError(error);
}
