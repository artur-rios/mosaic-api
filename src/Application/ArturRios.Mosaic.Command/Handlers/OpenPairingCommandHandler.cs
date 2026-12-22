using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Command.Validators;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Pairings;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Mosaic.Shared.Pairings;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     Opens a pairing from an unlocked full device of the account (UC-11 steps 1–2, FR-VK-09): for a full device, which
///     will receive the vault key, or for an agent device and its projects, at least one (AF-07), each a project key of
///     the vault that is not retired. Answers the QR code's identifier and one-time secret and the 8-character code, this
///     once; it keeps only their hashes, and the pairing expires after <see cref="PairingSettings.Lifetime" />.
/// </summary>
/// <remarks>
///     <para>
///         Only a full device opens one (System Requirements Document §7); the device is unlocked when it can seal the
///         keys, which only it can check: the server sees that at the approval, when sealed keys arrive.
///     </para>
///     <para>
///         Opening one also removes the account's finished pairings, and every pairing that expired more than a day ago,
///         so codes and sealed keys never pile up. A code that happens to equal one in use is drawn again.
///     </para>
///     <para>Neither the secret nor the code is logged (NFR-10).</para>
/// </remarks>
public class OpenPairingCommandHandler(
    IAsyncReadOnlyRepository<Device, long> devices,
    IAsyncReadOnlyRepository<VaultEnvelope, long> envelopes,
    IAsyncReadOnlyRepository<ContentKey, long> contentKeys,
    IAsyncRepository<Pairing, long> pairings,
    PairingSettings settings,
    TimeProvider clock,
    ILogger<OpenPairingCommandHandler> logger)
    : ICommandHandlerAsync<OpenPairingCommand, OpenPairingCommandOutput>
{
    /// <summary>How many codes are drawn before giving up, when each equals one in use.</summary>
    public const int CodeAttempts = 3;

    /// <summary>How long an expired pairing of any account is kept, so its new device is told it expired (AF-01).</summary>
    public static readonly TimeSpan ExpiredKeptFor = TimeSpan.FromDays(1);

    private static readonly OpenPairingCommandValidator s_validator = new();

    public async Task<DataOutput<OpenPairingCommandOutput?>> HandleAsync(OpenPairingCommand command,
        CancellationToken cancellationToken = default)
    {
        if (command.CallerKind != DeviceKind.Full)
        {
            MosaicMetrics.AgentDeviceRefused("pairing");

            return Failure(PairingMessages.AgentDeviceCannotPair);
        }

        var validation = await s_validator.ValidateAsync(command, cancellationToken);

        if (!validation.IsValid)
        {
            return Failure([.. validation.Errors.Select(error => error.ErrorMessage).Distinct()]);
        }

        var caller = await devices.Query()
            .Where(x => x.PublicId == command.DeviceId && x.Account.PublicId == command.AccountId)
            .Select(x => new { x.Id, x.AccountId })
            .FirstOrDefaultAsync(cancellationToken);

        if (caller is null)
        {
            return Failure(AccountMessages.AccountNotFound);
        }

        if (!await envelopes.Query().AnyAsync(x => x.AccountId == caller.AccountId, cancellationToken))
        {
            return Failure(VaultMessages.VaultNotFound);
        }

        RegisterDeviceInputValidator.TryParse<DeviceKind>(command.DeviceKind, out var kind);
        List<ContentKey> projectKeys = [];

        if (kind == DeviceKind.Agent)
        {
            var ids = command.ContentKeyIds!.Select(id => Guid.ParseExact(id, "D")).ToList();
            projectKeys = await contentKeys.Query()
                .Where(x => x.AccountId == caller.AccountId && ids.Contains(x.PublicId)
                                                            && x.Kind == ContentKeyKind.Project && x.RetiredAt == null
                                                            && x.ReplacedAt == null)
                .ToListAsync(cancellationToken);

            if (projectKeys.Count != ids.Count)
            {
                logger.LogInformation("Refused to open a pairing: a chosen key is not a project key of the vault");

                return Failure(PairingMessages.ProjectUnknown);
            }
        }

        await RemoveFinishedAsync(caller.AccountId);

        for (var attempt = 1; attempt <= CodeAttempts; attempt++)
        {
            var now = clock.GetUtcNow();
            var secret = PairingTokens.New();
            var code = PairingCodes.New();
            var pairing = Pairing.Open(caller.AccountId, caller.Id, kind, projectKeys, PairingTokens.HashOf(secret),
                PairingCodes.HashOf(code), now, settings.Lifetime);

            var saved = await pairings.CreateAsync(pairing, CancellationToken.None);

            if (saved.Success)
            {
                logger.LogInformation("Opened a pairing for a {Kind} device with {Projects} projects", kind,
                    projectKeys.Count);

                return DataOutput<OpenPairingCommandOutput?>.New
                    .WithData(new OpenPairingCommandOutput
                    {
                        PairingId = pairing.PublicId,
                        Secret = secret,
                        Code = code,
                        DeviceKind = kind.ToString(),
                        ContentKeyIds = [.. projectKeys.Select(key => key.PublicId).Order()],
                        ExpiresAt = pairing.ExpiresAt
                    })
                    .WithMessage(PairingMessages.PairingOpened);
            }

            if (!saved.Errors.Contains(RelationalErrors.UniqueViolationMessage))
            {
                logger.LogError("Could not save a pairing: {Errors}", saved.Errors);

                return Failure(PairingMessages.PairingUnavailable);
            }

            logger.LogInformation("A new pairing's code equalled one in use; drawing another");
        }

        return Failure(PairingMessages.PairingUnavailable);
    }

    /// <summary>
    ///     Removes the account's finished pairings, and every pairing that expired more than <see cref="ExpiredKeptFor" />
    ///     ago; a failure only leaves them for the next pairing to remove.
    /// </summary>
    private async Task RemoveFinishedAsync(long accountId)
    {
        var now = clock.GetUtcNow();
        var longExpired = now - ExpiredKeptFor;
        var finished = await pairings.Query()
            .Where(x => (x.AccountId == accountId
                         && (x.Status == PairingStatus.Claimed || x.Status == PairingStatus.Declined
                                                               || x.Status == PairingStatus.Expired
                                                               || x.ExpiresAt <= now))
                        || x.ExpiresAt <= longExpired)
            .Select(x => x.Id)
            .Take(1000)
            .ToListAsync(CancellationToken.None);

        if (finished.Count == 0)
        {
            return;
        }

        var removed = await pairings.DeleteRangeAsync(finished, CancellationToken.None);

        if (!removed.Success)
        {
            logger.LogWarning("Could not remove finished pairings: {Errors}", removed.Errors);
        }
    }

    private static DataOutput<OpenPairingCommandOutput?> Failure(params string[] errors) =>
        DataOutput<OpenPairingCommandOutput?>.New.WithErrors(errors);
}
