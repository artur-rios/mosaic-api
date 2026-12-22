using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     Signs the calling device out (UC-06 step 2, FR-AC-13): ends its device session, so its access token and its
///     renewal token stop working at once (FR-AC-12), and then relays the sign-out to Heimdall for a Google identity.
/// </summary>
/// <remarks>
///     <para>
///         Any device may sign itself out, an agent device included (the Authorization Matrix's "Renew a session, sign
///         out"); only its own session ends, never another device's of the account. A session that has already ended
///         reads as signed out, so two sign-outs racing each other both succeed. Ending a session that is no longer
///         there (its device or account deleted meanwhile) reads as the session having ended.
///     </para>
///     <para>
///         A renewal can change the session between its read and the write that ends it; the write then fails on the
///         row's concurrency tokens, and the session is read again and ended anew, up to <see cref="EndAttempts" />
///         times. The other way round, a renewal that read the session before it ended cannot be saved after, so a
///         signed-out session never comes back.
///     </para>
///     <para>
///         The relay comes once the session has ended, and never undoes or fails the sign-out: what stops the device's
///         tokens working is Mosaic's own session. Today it relays nothing (<see cref="IGoogleSignOutRelay" />).
///     </para>
///     <para>No token or identity is logged (NFR-10): the log says what was decided, and why.</para>
/// </remarks>
public class SignOutCommandHandler(
    IAsyncRepository<DeviceSession, long> sessions,
    IGoogleSignOutRelay googleSignOut,
    TimeProvider clock,
    ILogger<SignOutCommandHandler> logger)
    : ICommandHandlerAsync<SignOutCommand, SignOutCommandOutput>
{
    /// <summary>How many times ending the session is tried while concurrent renewals keep changing it.</summary>
    public const int EndAttempts = 3;

    public async Task<DataOutput<SignOutCommandOutput?>> HandleAsync(SignOutCommand command,
        CancellationToken cancellationToken = default)
    {
        for (var attempt = 1; attempt <= EndAttempts; attempt++)
        {
            var session = await sessions.Query()
                .Include(x => x.Device).ThenInclude(x => x.Account)
                .FirstOrDefaultAsync(x => x.Device.PublicId == command.DeviceId
                                          && x.Device.Account.PublicId == command.AccountId, CancellationToken.None);

            if (session is null)
            {
                logger.LogWarning("Refused a sign-out: the device's session is no longer there");

                return Failure(IdentityMessages.SessionEnded);
            }

            if (session.IsEnded)
            {
                logger.LogInformation("A device signed out whose session had already ended");

                return SignedOut();
            }

            session.End(clock.GetUtcNow());

            var saved = await sessions.UpdateAsync(session, CancellationToken.None);

            if (saved.Success)
            {
                var device = session.Device;
                logger.LogInformation("Signed out a {Platform} {Client} device", device.Platform, device.Client);

                await RelayAsync(device.Account.HeimdallIdentityId);

                return SignedOut();
            }

            if (!saved.Errors.Contains(RelationalErrors.ConcurrencyMessage))
            {
                logger.LogError("Could not end a device session at sign-out: {Errors}", saved.Errors);

                return Failure(IdentityMessages.SignOutUnavailable);
            }

            logger.LogWarning("A device session changed while it was being signed out; reading it again");
        }

        logger.LogError("Could not end a device session at sign-out: it kept changing while it was being ended");

        return Failure(IdentityMessages.SignOutUnavailable);
    }

    /// <summary>
    ///     Relays the sign-out to Heimdall without letting its failure reach the device: the session has already ended.
    ///     The failure is logged by its type only, since an exception's message may quote what was sent.
    /// </summary>
    private async Task RelayAsync(Guid identityId)
    {
        try
        {
            await googleSignOut.RelayAsync(identityId, CancellationToken.None);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            logger.LogWarning("Could not relay a sign-out to Heimdall ({Failure})", exception.GetType().Name);
        }
    }

    private static DataOutput<SignOutCommandOutput?> SignedOut() =>
        DataOutput<SignOutCommandOutput?>.New
            .WithData(new SignOutCommandOutput())
            .WithMessage(IdentityMessages.SignedOut);

    private static DataOutput<SignOutCommandOutput?> Failure(string error) =>
        DataOutput<SignOutCommandOutput?>.New.WithError(error);
}
