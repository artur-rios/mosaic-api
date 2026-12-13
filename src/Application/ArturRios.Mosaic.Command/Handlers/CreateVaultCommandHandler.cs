using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Data.Relational.Core.Transactions;
using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Command.Validators;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Vault;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     Creates the calling device's vault (UC-09 step 4, FR-VK-03): stores the account's passphrase and recovery envelopes
///     and its first content keys, every key wrapped on the device, and refuses a second vault for the same account with
///     a conflict (AF-03).
/// </summary>
/// <remarks>
///     <para>
///         Everything is stored in one transaction, the envelopes first: two devices of the account creating its vault at
///         once both find none, and the one that saves second fails on the envelopes' one-of-each-kind-per-account index,
///         storing nothing, and is answered as AF-03, so it goes on to unlock the vault the other one made (UC-10). One
///         vault per account always holds: a vault is either both envelopes and its content keys, or nothing.
///     </para>
///     <para>
///         Only the account's full devices may create it (System Requirements Document §7): an agent device never makes
///         or receives the vault key. The keys do not count against the account's quota: they are not items (AF-04 is
///         sync's, UC-15).
///     </para>
///     <para>
///         The server cannot read what it stores, and never logs it (FR-VK-14, NFR-10): the log says what was decided and
///         how many keys, never a byte of them.
///     </para>
/// </remarks>
public class CreateVaultCommandHandler(
    IAsyncReadOnlyRepository<Account, long> accounts,
    IAsyncRepository<VaultEnvelope, long> envelopes,
    IAsyncRepository<ContentKey, long> contentKeys,
    IAsyncRepository<FormerDevice, long> formerDevices,
    IAsyncUnitOfWork unitOfWork,
    TimeProvider clock,
    ILogger<CreateVaultCommandHandler> logger)
    : ICommandHandlerAsync<CreateVaultCommand, CreateVaultCommandOutput>
{
    private static readonly CreateVaultCommandValidator s_validator = new();

    public async Task<DataOutput<CreateVaultCommandOutput?>> HandleAsync(CreateVaultCommand command,
        CancellationToken cancellationToken = default)
    {
        if (command.DeviceKind != DeviceKind.Full)
        {
            MosaicMetrics.AgentDeviceRefused("vault-creation");

            return Failure(VaultMessages.AgentDeviceCannotCreate);
        }

        var validation = await s_validator.ValidateAsync(command, cancellationToken);

        if (!validation.IsValid)
        {
            return Failure([.. validation.Errors.Select(error => error.ErrorMessage).Distinct()]);
        }

        var accountId = await accounts.Query()
            .Where(x => x.PublicId == command.AccountId)
            .Select(x => (long?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (accountId is not { } id)
        {
            return Failure(AccountMessages.AccountNotFound);
        }

        if (await envelopes.Query().AnyAsync(x => x.AccountId == id, cancellationToken))
        {
            logger.LogInformation("Refused a vault's creation: the account already has one");

            return Failure(VaultMessages.VaultExists);
        }

        var vault = Read(command);

        if (vault.FormerDevices.Count > 0)
        {
            var former = vault.FormerDevices.Select(device => device.PublicId).ToList();

            // A device of this server is never a former one: its signatures are checked as the device list says.
            var listed = await accounts.Query()
                .Where(x => x.Id == id)
                .SelectMany(x => x.Devices)
                .AnyAsync(x => former.Contains(x.PublicId), cancellationToken);

            if (listed)
            {
                return Failure(VaultMessages.FormerDeviceIsListed);
            }
        }

        return await StoreAsync(id, vault);
    }

    /// <summary>The command's keys, already validated.</summary>
    private static NewVault Read(CreateVaultCommand command)
    {
        CreateVaultCommandValidator.TryRead(command.PassphraseEnvelope, out var passphrase);
        CreateVaultCommandValidator.TryRead(command.RecoveryEnvelope, out var recovery);

        return new NewVault(passphrase, recovery,
        [
            .. command.ContentKeys!.Select(input =>
            {
                CreateVaultCommandValidator.TryRead(input, out var key);

                return key;
            })
        ])
        {
            FormerDevices =
            [
                .. (command.FormerDevices ?? []).Select(input =>
                {
                    CreateVaultCommandValidator.TryRead(input, out var device);

                    return device;
                })
            ]
        };
    }

    /// <summary>Stores the envelopes, then the content keys, in one transaction: all of them, or none.</summary>
    private async Task<DataOutput<CreateVaultCommandOutput?>> StoreAsync(long accountId, NewVault vault)
    {
        var now = clock.GetUtcNow();
        string[] failed = [];

        // A failed write rolls the transaction back by throwing, once its errors, which say why, are kept.
        void Check<T>(DataOutput<T> output)
        {
            if (output.Success)
            {
                return;
            }

            failed = [.. output.Errors];

            throw new VaultNotStoredException();
        }

        // Not with the request's token: a creation that has begun stores everything or nothing.
        var stored = await unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            var envelopesStored = await envelopes.CreateRangeAsync(
            [
                VaultEnvelope.Of(accountId, VaultEnvelopeKind.Passphrase, vault.Passphrase, now),
                VaultEnvelope.Of(accountId, VaultEnvelopeKind.Recovery, vault.Recovery, now)
            ], CancellationToken.None);

            Check(envelopesStored);

            var keysStored = await contentKeys.CreateRangeAsync(
                [.. vault.ContentKeys.Select(key => ContentKey.Of(accountId, key))], CancellationToken.None);

            Check(keysStored);

            if (vault.FormerDevices.Count > 0)
            {
                var formerStored = await formerDevices.CreateRangeAsync(
                    [.. vault.FormerDevices.Select(device => FormerDevice.Of(accountId, device))], CancellationToken.None);

                Check(formerStored);
            }
        }, CancellationToken.None);

        if (stored.Success)
        {
            logger.LogInformation("Created a vault with {ContentKeys} content keys and {FormerDevices} former devices",
                vault.ContentKeys.Count, vault.FormerDevices.Count);

            return DataOutput<CreateVaultCommandOutput?>.New
                .WithData(new CreateVaultCommandOutput { Created = true, ContentKeys = vault.ContentKeys.Count })
                .WithMessage(VaultMessages.VaultCreated);
        }

        // Another device of the account stored its vault between the check and this transaction (AF-03).
        if (failed.Contains(RelationalErrors.UniqueViolationMessage))
        {
            logger.LogInformation("Refused a vault's creation: another device of the account created one meanwhile");

            return Failure(VaultMessages.VaultExists);
        }

        logger.LogError("Could not store a vault's keys: {Errors}", failed.Length > 0 ? failed : stored.Errors);

        return Failure(VaultMessages.VaultUnavailable);
    }

    private static DataOutput<CreateVaultCommandOutput?> Failure(params string[] errors) =>
        DataOutput<CreateVaultCommandOutput?>.New.WithErrors(errors);

    /// <summary>Thrown inside the transaction so it rolls back.</summary>
    private sealed class VaultNotStoredException : Exception;
}
