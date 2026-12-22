using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Moving;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Mosaic.Shared.Moving;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     Records that a device moved the account's vault to another remote (UC-55 step 4, FR-RM-05), and tells the account's
///     devices live (step 5). From then on the server answers the change feed and every write with the move, so the other
///     devices stop syncing here and connect to the new remote, while it keeps serving what it holds for download (AF-04).
/// </summary>
/// <remarks>
///     <para>
///         Recording is idempotent: the same move again answers the record that stands, so a device whose answer was lost
///         tries again safely. Another move, while one stands, is a conflict answered with the one that stands: a vault
///         moves from here once. Of two recordings at once, the second fails on the account's one-move index and reads the
///         first.
///     </para>
///     <para>
///         It is recorded whatever the account's subscription (AF-04): a hosted account whose subscription ended still
///         moves its vault away. Only a full device moves the vault (System Requirements Document §7), and only a vault
///         that exists. Nothing of the vault is deleted: a later account closure or the server's retention does (UC-76).
///         The log never holds the address.
///     </para>
/// </remarks>
public class RecordVaultMoveCommandHandler(
    IAsyncReadOnlyRepository<Account, long> accounts,
    IAsyncReadOnlyRepository<VaultEnvelope, long> envelopes,
    IAsyncReadOnlyRepository<Device, long> devices,
    IAsyncRepository<VaultMove, long> moves,
    ILiveConnections live,
    TimeProvider clock,
    ILogger<RecordVaultMoveCommandHandler> logger)
    : ICommandHandlerAsync<RecordVaultMoveCommand, RecordVaultMoveCommandOutput>
{
    public async Task<DataOutput<RecordVaultMoveCommandOutput?>> HandleAsync(RecordVaultMoveCommand command,
        CancellationToken cancellationToken = default)
    {
        if (command.DeviceKind != DeviceKind.Full)
        {
            MosaicMetrics.AgentDeviceRefused("vault-move");

            return Failure(null, VaultMessages.AgentDeviceCannotMove);
        }

        if (TargetOf(command) is not { } target)
        {
            return Failure(null, VaultMessages.VaultMoveTargetInvalid);
        }

        var accountId = await accounts.Query()
            .Where(x => x.PublicId == command.AccountId)
            .Select(x => (long?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (accountId is not { } id)
        {
            return Failure(null, AccountMessages.AccountNotFound);
        }

        if (!await envelopes.Query().AnyAsync(x => x.AccountId == id, cancellationToken))
        {
            return Failure(null, VaultMessages.VaultNotFound);
        }

        if (await StandingAsync(id, target, cancellationToken) is { } standing)
        {
            return standing;
        }

        var deviceId = await devices.Query()
            .Where(x => x.AccountId == id && x.PublicId == command.DeviceId)
            .Select(x => (long?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (deviceId is not { } device)
        {
            return Failure(null, AccountMessages.AccountNotFound);
        }

        // Not with the request's token: a move being recorded is recorded, even if the device stops waiting.
        var created = await moves.CreateAsync(VaultMove.Of(id, device, target, clock.GetUtcNow()),
            CancellationToken.None);

        if (!created.Success)
        {
            if (created.Errors.Contains(RelationalErrors.UniqueViolationMessage)
                && await StandingAsync(id, target, CancellationToken.None) is { } raced)
            {
                return raced;
            }

            logger.LogError("Could not record a vault's move: {Errors}", created.Errors);

            return Failure(null, VaultMessages.VaultMoveUnavailable);
        }

        var moved = (await ReadAsync(id, CancellationToken.None))!;
        logger.LogInformation("Recorded a vault's move to a {Kind}", moved.Kind);
        await live.VaultMovedAsync(command.AccountId, moved, CancellationToken.None);

        return DataOutput<RecordVaultMoveCommandOutput?>.New
            .WithData(new RecordVaultMoveCommandOutput { Moved = moved })
            .WithMessage(VaultMessages.VaultMoveRecorded);
    }

    /// <summary>Where the command says the vault went, when it is a target the server records.</summary>
    private static VaultMoveTarget? TargetOf(RecordVaultMoveCommand command)
    {
        var kind = command.Kind switch
        {
            nameof(VaultMoveKind.Server) => VaultMoveKind.Server,
            nameof(VaultMoveKind.Device) => VaultMoveKind.Device,
            nameof(VaultMoveKind.Folder) => VaultMoveKind.Folder,
            nameof(VaultMoveKind.Dropbox) => VaultMoveKind.Dropbox,
            nameof(VaultMoveKind.OneDrive) => VaultMoveKind.OneDrive,
            _ => (VaultMoveKind?)null
        };

        if (kind is not { } known)
        {
            return null;
        }

        var target = new VaultMoveTarget(known, command.Address);

        return target.IsValid ? target : null;
    }

    /// <summary>
    ///     The answer when a move of the account's vault stands: the same as <paramref name="target" />, recorded already;
    ///     another, a conflict. Null when none stands.
    /// </summary>
    private async Task<DataOutput<RecordVaultMoveCommandOutput?>?> StandingAsync(long accountId,
        VaultMoveTarget target, CancellationToken cancellationToken)
    {
        var standing = await moves.Query()
            .Where(x => x.AccountId == accountId)
            .Select(x => new { x.Kind, x.Address })
            .FirstOrDefaultAsync(cancellationToken);

        if (standing is null)
        {
            return null;
        }

        var moved = await ReadAsync(accountId, cancellationToken);

        if (new VaultMoveTarget(standing.Kind, standing.Address).IsSameAs(target))
        {
            return DataOutput<RecordVaultMoveCommandOutput?>.New
                .WithData(new RecordVaultMoveCommandOutput { Moved = moved })
                .WithMessage(VaultMessages.VaultMoveAlreadyRecorded);
        }

        logger.LogInformation("Refused a vault's move: another one stands");

        return Failure(moved, VaultMessages.VaultMovedElsewhere);
    }

    /// <summary>The account's move with the device that made it; null when it has none.</summary>
    private async Task<VaultMoveOutput?> ReadAsync(long accountId, CancellationToken cancellationToken)
    {
        var move = await moves.Query()
            .Where(x => x.AccountId == accountId)
            .Select(x => new { x.Kind, x.Address, x.MovedAt, x.DeviceId })
            .FirstOrDefaultAsync(cancellationToken);

        if (move is null)
        {
            return null;
        }

        var device = await devices.Query()
            .Where(x => x.Id == move.DeviceId)
            .Select(x => new { x.PublicId, x.Name })
            .FirstAsync(cancellationToken);

        return new VaultMoveOutput
        {
            Kind = move.Kind.ToString(),
            Address = move.Address,
            MovedAt = move.MovedAt,
            DeviceId = device.PublicId,
            DeviceName = device.Name
        };
    }

    private static DataOutput<RecordVaultMoveCommandOutput?> Failure(VaultMoveOutput? moved, params string[] errors) =>
        DataOutput<RecordVaultMoveCommandOutput?>.New
            .WithData(moved is null ? null : new RecordVaultMoveCommandOutput { Moved = moved })
            .WithErrors(errors);
}
