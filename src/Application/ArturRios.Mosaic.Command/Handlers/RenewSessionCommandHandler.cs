using System.Globalization;
using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Sessions;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Mosaic.Shared.Security;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     Exchanges a device's renewal token for a new access token and a new renewal token (UC-05, FR-AC-10, FR-AC-11):
///     finds the session by the token's hash, checks the token is its current one and unexpired, asks whether the
///     identity is still active, then replaces the token, records the device as active and issues the access token.
/// </summary>
/// <remarks>
///     <para>
///         Every refusal reads the same, the session has ended, so a caller learns nothing about which tokens exist
///         (AF-01). An unknown token changes nothing, since it names no session; an already used one, an expired one, or
///         an identity Heimdall no longer reports active (AF-02) ends the session. A used token presented again means
///         two holders of one session, the device and whoever copied the token, and the server cannot tell which is
///         which, so both lose it. Heimdall unavailable (AF-03) answers 503 and changes nothing.
///     </para>
///     <para>
///         Renewal tokens are single-use (NFR-09) even against two renewals racing with the same token: the write
///         succeeds only where the stored hash is still the one read (it is the row's concurrency token), so one
///         renewal wins and the other ends the session as a reuse. The app and the CLI serialize their renewals so this
///         never happens to them.
///     </para>
///     <para>
///         Once a token names a session, the request spends that session's renewal budget
///         (<see cref="RateLimitScopes.SessionRenewal" />, NFR-08), whatever the address, and is refused with 429 when it
///         is spent; the session is kept, since the device that holds it may be the one retrying. An unknown token
///         spends only its address's budget (the <c>session-renewal-address</c> policy).
///     </para>
///     <para>
///         No token, hash or identity is logged (NFR-10): the log says what was decided, and why.
///     </para>
/// </remarks>
public class RenewSessionCommandHandler(
    IAsyncRepository<DeviceSession, long> sessions,
    IIdentityStatusChecker identities,
    ITargetRateLimiter limiter,
    IRenewalTokenIssuer renewalTokens,
    IAccessTokenIssuer accessTokens,
    TimeProvider clock,
    ILogger<RenewSessionCommandHandler> logger)
    : ICommandHandlerAsync<RenewSessionCommand, RenewSessionCommandOutput>
{
    /// <summary>The longest token looked up: the server's renewal tokens have 43 characters.</summary>
    public const int MaximumTokenLength = 512;

    /// <summary>How many times ending a session is tried while concurrent renewals keep changing it.</summary>
    public const int EndAttempts = 3;

    public async Task<DataOutput<RenewSessionCommandOutput?>> HandleAsync(RenewSessionCommand command,
        CancellationToken cancellationToken = default)
    {
        if (command.RenewalToken?.Trim() is not { Length: > 0 and <= MaximumTokenLength } token)
        {
            return Ended();
        }

        var hash = RenewalTokens.HashOf(token);
        var session = await sessions.Query()
            .Include(x => x.Device).ThenInclude(x => x.Account)
            .FirstOrDefaultAsync(x => x.RenewalTokenHash.SequenceEqual(hash)
                                      || (x.PreviousRenewalTokenHash != null &&
                                          x.PreviousRenewalTokenHash.SequenceEqual(hash)),
                cancellationToken);

        if (session is null)
        {
            logger.LogInformation("Refused a session renewal: its renewal token is unknown");

            return Ended();
        }

        if (!limiter.TryAcquire(RateLimitScopes.SessionRenewal, session.Id.ToString(CultureInfo.InvariantCulture)))
        {
            logger.LogWarning("Refused a session renewal: the session spent its renewal budget");

            return RateLimitedOutput.Refuse<RenewSessionCommandOutput?>(IdentityMessages.TooManyAttempts,
                limiter.WindowOf(RateLimitScopes.SessionRenewal));
        }

        if (session.IsEnded)
        {
            logger.LogInformation("Refused a session renewal: the session has ended");

            return Ended();
        }

        var now = clock.GetUtcNow();

        if (!session.IsCurrent(hash))
        {
            logger.LogWarning("Ending a device session: a renewal token it already used was presented again");

            return await EndAsync(session, reload: false);
        }

        if (session.HasExpiredAt(now))
        {
            logger.LogInformation("Ending a device session: its renewal token has expired");

            return await EndAsync(session, reload: false);
        }

        switch (await identities.CheckAsync(session.Device.Account.HeimdallIdentityId, cancellationToken))
        {
            case IdentityStatus.Gone:
                logger.LogInformation("Ending a device session: Heimdall no longer reports its identity active");

                return await EndAsync(session, reload: false);
            case IdentityStatus.Unavailable:
                logger.LogWarning("A session could not be renewed: Heimdall is unavailable");

                return Failure(IdentityMessages.RenewalUnavailable);
        }

        var renewal = renewalTokens.Issue();
        session.Renew(new RenewalGrant(renewal.Hash, renewal.ExpiresAt), now);

        var saved = await sessions.UpdateAsync(session, CancellationToken.None);

        if (!saved.Success)
        {
            if (saved.Errors.Contains(RelationalErrors.ConcurrencyMessage))
            {
                logger.LogWarning("Ending a device session: another renewal used the same renewal token first");

                return await EndAsync(session, reload: true);
            }

            logger.LogError("Could not save a renewed device session: {Errors}", saved.Errors);

            return Failure(IdentityMessages.RenewalUnavailable);
        }

        var device = session.Device;
        var access = accessTokens.Issue(new DeviceSessionIdentity(device.Account.PublicId, device.PublicId, device.Kind));

        logger.LogInformation("Renewed the session of a {Platform} {Client} device", device.Platform, device.Client);

        return DataOutput<RenewSessionCommandOutput?>.New
            .WithData(new RenewSessionCommandOutput
            {
                AccountId = device.Account.PublicId,
                DeviceId = device.PublicId,
                AccessToken = access.Token,
                AccessTokenExpiresAt = access.ExpiresAt,
                RenewalToken = renewal.Token,
                RenewalTokenExpiresAt = renewal.ExpiresAt
            })
            .WithMessage(IdentityMessages.SessionRenewed);
    }

    /// <summary>
    ///     Ends <paramref name="session" /> and answers that it has ended. A concurrent renewal can change the row between
    ///     the read and the write; the session is then read again and ended anew, up to <see cref="EndAttempts" />
    ///     times. <paramref name="reload" /> reads it again before the first attempt, when the copy in hand holds a
    ///     renewal that was never saved.
    /// </summary>
    private async Task<DataOutput<RenewSessionCommandOutput?>> EndAsync(DeviceSession session, bool reload)
    {
        var id = session.Id;
        DeviceSession? current = session;

        for (var attempt = 1; attempt <= EndAttempts; attempt++)
        {
            if (reload || attempt > 1)
            {
                current = await sessions.Query().FirstOrDefaultAsync(x => x.Id == id, CancellationToken.None);

                if (current is null)
                {
                    return Ended();
                }
            }

            current.End(clock.GetUtcNow());

            var saved = await sessions.UpdateAsync(current, CancellationToken.None);

            if (saved.Success)
            {
                return Ended();
            }

            if (!saved.Errors.Contains(RelationalErrors.ConcurrencyMessage))
            {
                logger.LogError("Could not end a device session: {Errors}", saved.Errors);

                return Ended();
            }
        }

        logger.LogError("Could not end a device session: it kept changing while it was being ended");

        return Ended();
    }

    private static DataOutput<RenewSessionCommandOutput?> Ended() => Failure(IdentityMessages.SessionEnded);

    private static DataOutput<RenewSessionCommandOutput?> Failure(string error) =>
        DataOutput<RenewSessionCommandOutput?>.New.WithError(error);
}
