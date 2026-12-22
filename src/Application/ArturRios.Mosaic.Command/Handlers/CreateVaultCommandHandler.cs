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
using ArturRios.Mosaic.Shared.Sync;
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
///         A vault the server deleted after its subscription ended (UC-76 step 3) is uploaded again the same way, by a
///         device that holds it: only once a subscription accepts uploads again, at the vault key version that device
///         holds, which its other devices hold too, and the account's deletion mark is cleared with it, so the devices sync
///         it again.
///     </para>
///     <para>
///         The server cannot read what it stores, and never logs it (FR-VK-14, NFR-10): the log says what was decided and
///         how many keys, never a byte of them.
///     </para>
/// </remarks>
public class CreateVaultCommandHandler(
    IAsyncRepository<Account, long> accounts,
    IAsyncRepository<VaultEnvelope, long> envelopes,
    IAsyncRepository<ContentKey, long> contentKeys,
    IAsyncRepository<FormerDevice, long> formerDevices,
    IAsyncUnitOfWork unitOfWork,
    IUploadAllowance allowances,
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

        var account = await accounts.Query().FirstOrDefaultAsync(x => x.PublicId == command.AccountId, cancellationToken);

        if (account is null)
        {
            return Failure(AccountMessages.AccountNotFound);
        }

        var id = account.Id;

        if (await envelopes.Query().AnyAsync(x => x.AccountId == id, cancellationToken))
        {
            logger.LogInformation("Refused a vault's creation: the account already has one");

            return Failure(VaultMessages.VaultExists);
        }

        // A vault the server deleted after its subscription ended (UC-76) goes up again only into a live subscription,
        // which is what then keeps it; until then its devices hold it alone.
        if (account.VaultDeletedAt is not null)
        {
            // Only a device that holds the vault uploads it again, naming the key version it holds: a device creating a
            // new vault, as a device new to the account would, is told the vault was deleted instead, so it never takes
            // the place of the one the other devices hold.
            if (command.VaultKeyVersion is null)
            {
                logger.LogInformation("Refused a new vault over one the server deleted: no key version was named");

                return Failure(VaultMessages.VaultDeleted);
            }

            var allowance = await allowances.ForAccountAsync(command.AccountId, cancellationToken);

            if (allowance.PaymentOverdue)
            {
                logger.LogInformation("Refused a deleted vault's upload: a payment of the subscription is overdue");

                return Failure(VaultMessages.PaymentOverdueToUpload);
            }

            if (allowance.PaymentsEnabled && !allowance.SubscriptionActive)
            {
                logger.LogInformation("Refused a deleted vault's upload: the account has no active subscription");

                return Failure(VaultMessages.SubscriptionRequiredToUpload);
            }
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

        return await StoreAsync(account, vault, account.VaultDeletedAt is null ? 1 : command.VaultKeyVersion ?? 1);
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
    private async Task<DataOutput<CreateVaultCommandOutput?>> StoreAsync(Account account, NewVault vault,
        int vaultKeyVersion)
    {
        var accountId = account.Id;
        var uploadedAgain = account.VaultDeletedAt is not null;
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
            VaultEnvelope[] made =
            [
                VaultEnvelope.Of(accountId, VaultEnvelopeKind.Passphrase, vault.Passphrase, now),
                VaultEnvelope.Of(accountId, VaultEnvelopeKind.Recovery, vault.Recovery, now)
            ];

            foreach (var envelope in made)
            {
                envelope.VaultKeyVersion = vaultKeyVersion;
            }

            var envelopesStored = await envelopes.CreateRangeAsync(made, CancellationToken.None);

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

            if (uploadedAgain)
            {
                // The vault is back (UC-76): its devices sync it again rather than wait for it.
                account.VaultDeletedAt = null;
                Check(await accounts.UpdateAsync(account, CancellationToken.None));
            }
        }, CancellationToken.None);

        if (stored.Success)
        {
            logger.LogInformation(
                "Created a vault with {ContentKeys} content keys and {FormerDevices} former devices{UploadedAgain}",
                vault.ContentKeys.Count, vault.FormerDevices.Count,
                uploadedAgain ? ", uploaded again after the server deleted it" : string.Empty);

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
