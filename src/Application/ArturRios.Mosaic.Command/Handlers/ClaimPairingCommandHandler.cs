using System.Globalization;
using System.Security.Cryptography;
using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Pairings;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Mosaic.Shared.Security;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     The new device claims its pairing (UC-11 step 6), anonymously, with the claim token its request was answered
///     with, asking again every few seconds until the User decides. Once approved, the server registers it with its kind
///     and, for an agent device, its projects (FR-DV-05), grants it the keys sealed to it, opens its device session
///     (FR-AC-09) and answers both; the pairing is used and never claimed again.
/// </summary>
/// <remarks>
///     <para>
///         While the User has not decided the answer is that it waits (202); declined (AF-03) and expired (AF-01) are
///         answered as gone (410). A pairing identifier and token that do not match, or a pairing already claimed, are
///         not found (AF-02). Once the token names a pairing, its claims spend that pairing's budget
///         (<see cref="RateLimitScopes.PairingClaim" />, NFR-08).
///     </para>
///     <para>
///         Two claims at once register one device: the pairing's status is its row's concurrency token, and it is saved
///         with the device. Nothing secret is logged (NFR-10).
///     </para>
/// </remarks>
public class ClaimPairingCommandHandler(
    IAsyncRepository<Pairing, long> pairings,
    IAsyncReadOnlyRepository<Account, long> accounts,
    IAsyncRepository<Device, long> devices,
    ITargetRateLimiter limiter,
    IRenewalTokenIssuer renewalTokens,
    IAccessTokenIssuer accessTokens,
    TimeProvider clock,
    ILogger<ClaimPairingCommandHandler> logger)
    : ICommandHandlerAsync<ClaimPairingCommand, ClaimPairingCommandOutput>
{
    public async Task<DataOutput<ClaimPairingCommandOutput?>> HandleAsync(ClaimPairingCommand command,
        CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParseExact(command.PairingId, "D", out var publicId)
            || command.ClaimToken is not { Length: > 0 and <= PairingTokens.MaximumLength } claimToken)
        {
            return Failure(PairingMessages.ClaimRequired);
        }

        var pairing = await pairings.Query()
            .Include(x => x.Keys)
            .FirstOrDefaultAsync(x => x.PublicId == publicId, cancellationToken);

        if (pairing?.ClaimTokenHash is null
            || !CryptographicOperations.FixedTimeEquals(pairing.ClaimTokenHash, PairingTokens.HashOf(claimToken)))
        {
            logger.LogInformation("Refused a pairing claim: its pairing and token match no pairing to claim");

            return Failure(PairingMessages.PairingNotFound);
        }

        if (!limiter.TryAcquire(RateLimitScopes.PairingClaim, pairing.Id.ToString(CultureInfo.InvariantCulture)))
        {
            logger.LogWarning("Refused a pairing claim: the pairing spent its claim budget");

            return RateLimitedOutput.Refuse<ClaimPairingCommandOutput?>(IdentityMessages.TooManyAttempts,
                limiter.WindowOf(RateLimitScopes.PairingClaim));
        }

        var now = clock.GetUtcNow();

        switch (pairing.StatusAt(now))
        {
            case PairingStatus.Requested:
                return DataOutput<ClaimPairingCommandOutput?>.New
                    .WithData(new ClaimPairingCommandOutput { Status = nameof(PairingStatus.Requested) })
                    .WithMessage(PairingMessages.PairingWaiting);
            case PairingStatus.Declined:
                logger.LogInformation("Told a new device its pairing was declined");

                return Failure(PairingMessages.PairingDeclined);
            case PairingStatus.Expired:
                logger.LogInformation("Told a new device its pairing expired");

                return Failure(PairingMessages.PairingExpired);
            case not PairingStatus.Approved:
                return Failure(PairingMessages.PairingNotFound);
        }

        return await ClaimAsync(pairing, now, cancellationToken);
    }

    /// <summary>Registers the new device with its grants and session, and marks the pairing used, in one save.</summary>
    private async Task<DataOutput<ClaimPairingCommandOutput?>> ClaimAsync(Pairing pairing, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var account = await accounts.Query().FirstAsync(x => x.Id == pairing.AccountId, cancellationToken);
        var sealedKeys = pairing.Keys
            .Select(key => new SealedKeyOutput
            {
                Kind = key.Kind.ToString(),
                ContentKeyId = key.ContentKeyPublicId,
                SealedKey = Convert.ToBase64String(key.SealedKey!)
            })
            .OrderBy(key => key.ContentKeyId)
            .ToList();

        var renewal = renewalTokens.Issue();
        var device = pairing.Claim(account, new RenewalGrant(renewal.Hash, renewal.ExpiresAt), now);

        // The pairing, read tracked, is saved with the device: both, or neither.
        var saved = await devices.CreateAsync(device, CancellationToken.None);

        if (!saved.Success)
        {
            if (saved.Errors.Contains(RelationalErrors.ConcurrencyMessage))
            {
                logger.LogInformation("Refused a pairing claim: another claim of the same pairing won");

                return Failure(PairingMessages.PairingNotFound);
            }

            logger.LogError("Could not save a paired device: {Errors}", saved.Errors);

            return Failure(PairingMessages.PairingUnavailable);
        }

        var access = accessTokens.Issue(new DeviceSessionIdentity(account.PublicId, device.PublicId, device.Kind));

        logger.LogInformation("Paired a {Platform} {Client} device as a {Kind} device with {Keys} sealed keys",
            device.Platform, device.Client, device.Kind, sealedKeys.Count);

        return DataOutput<ClaimPairingCommandOutput?>.New
            .WithData(new ClaimPairingCommandOutput
            {
                Status = nameof(PairingStatus.Claimed),
                AccountId = account.PublicId,
                DeviceId = device.PublicId,
                DeviceKind = device.Kind.ToString(),
                AccessToken = access.Token,
                AccessTokenExpiresAt = access.ExpiresAt,
                RenewalToken = renewal.Token,
                RenewalTokenExpiresAt = renewal.ExpiresAt,
                SealedKeys = sealedKeys
            })
            .WithMessage(PairingMessages.PairingClaimed);
    }

    private static DataOutput<ClaimPairingCommandOutput?> Failure(params string[] errors) =>
        DataOutput<ClaimPairingCommandOutput?>.New.WithErrors(errors);
}
