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
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     The User's answer on the device that opened the pairing (UC-11 steps 4–5, AF-03): an approval carries exactly the
///     keys the pairing hands over, each sealed on that device to the new device's X25519 public key (FR-VK-18), which the
///     server stores without reading (FR-VK-10); a decline closes it, and the new device is told so when it next claims.
/// </summary>
/// <remarks>
///     Only the full device that opened it reads or answers it; to any other device of any account it does not exist.
///     An approval is written only while the pairing is still requested, so it never overwrites a decline or the
///     lifetime's end. The sealed keys are never logged (NFR-10).
/// </remarks>
public class ApprovePairingCommandHandler(
    IAsyncRepository<Pairing, long> pairings,
    TimeProvider clock,
    ILogger<ApprovePairingCommandHandler> logger)
    : ICommandHandlerAsync<ApprovePairingCommand, ApprovePairingCommandOutput>
{
    private static readonly ApprovePairingCommandValidator s_validator = new();

    public async Task<DataOutput<ApprovePairingCommandOutput?>> HandleAsync(ApprovePairingCommand command,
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

        var pairing = await pairings.Query()
            .Include(x => x.Keys)
            .FirstOrDefaultAsync(x => x.PublicId == command.PairingId
                                      && x.CreatorDevice.PublicId == command.DeviceId
                                      && x.Account.PublicId == command.AccountId, cancellationToken);

        if (pairing is null)
        {
            return Failure(PairingMessages.PairingNotFound);
        }

        var now = clock.GetUtcNow();
        var status = pairing.StatusAt(now);

        if (command.Approved == false)
        {
            if (status is not (PairingStatus.Open or PairingStatus.Requested))
            {
                return Failure(PairingMessages.PairingFinished);
            }

            pairing.Decline(now);

            return await SaveAsync(pairing, PairingMessages.PairingClosed);
        }

        if (status != PairingStatus.Requested)
        {
            return Failure(status == PairingStatus.Open
                ? PairingMessages.PairingNotRequested
                : PairingMessages.PairingFinished);
        }

        List<SealedKey> sealedKeys =
        [
            .. command.SealedKeys!.Select(input =>
            {
                ApprovePairingCommandValidator.TryRead(input, out var key);

                return key;
            })
        ];

        if (!pairing.MatchesKeys(sealedKeys))
        {
            logger.LogInformation("Refused a pairing's approval: its sealed keys are not the pairing's");

            return Failure(PairingMessages.SealedKeysInvalid);
        }

        pairing.Approve(sealedKeys, now);

        return await SaveAsync(pairing, PairingMessages.PairingApproved);
    }

    private async Task<DataOutput<ApprovePairingCommandOutput?>> SaveAsync(Pairing pairing, string message)
    {
        var saved = await pairings.UpdateAsync(pairing, CancellationToken.None);

        if (!saved.Success)
        {
            if (saved.Errors.Contains(RelationalErrors.ConcurrencyMessage))
            {
                return Failure(PairingMessages.PairingFinished);
            }

            logger.LogError("Could not save a pairing's answer: {Errors}", saved.Errors);

            return Failure(PairingMessages.PairingUnavailable);
        }

        logger.LogInformation("A pairing for a {Kind} device was {Status}", pairing.DeviceKind, pairing.Status);

        return DataOutput<ApprovePairingCommandOutput?>.New
            .WithData(new ApprovePairingCommandOutput { Status = pairing.Status.ToString() })
            .WithMessage(message);
    }

    private static DataOutput<ApprovePairingCommandOutput?> Failure(params string[] errors) =>
        DataOutput<ApprovePairingCommandOutput?>.New.WithErrors(errors);
}
