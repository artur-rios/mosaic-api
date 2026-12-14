using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Data.Relational.Core.Transactions;
using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Keys;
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
///     Stores a new project's content key (UC-28 step 3, FR-VK-15): the key a full device made for the project, wrapped by
///     the vault key on that device. The account's other full devices fetch it with <c>GET /api/keys</c>, open it with the
///     vault key they hold, and so read the project's items when they arrive.
/// </summary>
/// <remarks>
///     <para>
///         The device makes the key's identifier and keeps the wrapped key it sends until the server holds it, so a try
///         whose answer was lost is sent again byte for byte: the same key under the same identifier answers that it was
///         already stored, and changes nothing. Another key under that identifier, which no device makes on purpose, is a
///         conflict, and the key stored first stays: the server never replaces a key items may already be encrypted with.
///         Two tries racing are told apart by the identifier's index, as the one that loses re-reads what won.
///     </para>
///     <para>
///         Only the account's full devices create keys (System Requirements Document §7): an agent device cannot create a
///         project (UC-28 AF-04). A key is made on its own only for a project; the personal key comes with the vault
///         (UC-09), so an account never holds two. Keys are not items and do not count against the quota (UC-09).
///     </para>
///     <para>
///         A key replacement (UC-59 step 3) stores here the successor of a project key a removed agent device held, naming
///         it: only the full device holding the replacement's claim does, and only for a key due without a successor yet.
///         The key replaced is marked in the same transaction, so no upload names it any more; it is retired once nothing
///         uses it. While another device holds the claim, no other key is stored: the replacement wraps every key the vault
///         keeps. A key wrapped by a vault key replaced since is refused, as no device could open it.
///     </para>
///     <para>The server cannot read what it stores, and never logs it (FR-VK-14, NFR-10).</para>
/// </remarks>
public class CreateContentKeyCommandHandler(
    IAsyncReadOnlyRepository<Account, long> accounts,
    IAsyncReadOnlyRepository<VaultEnvelope, long> envelopes,
    IAsyncRepository<ContentKey, long> contentKeys,
    IAsyncReadOnlyRepository<Device, long> devices,
    IAsyncReadOnlyRepository<KeyReplacementClaim, long> claims,
    IAsyncReadOnlyRepository<PendingKeyReplacement, long> pending,
    IAsyncUnitOfWork unitOfWork,
    ILiveConnections liveConnections,
    TimeProvider clock,
    ILogger<CreateContentKeyCommandHandler> logger)
    : ICommandHandlerAsync<CreateContentKeyCommand, CreateContentKeyCommandOutput>
{
    private static readonly CreateContentKeyCommandValidator s_validator = new();

    public async Task<DataOutput<CreateContentKeyCommandOutput?>> HandleAsync(CreateContentKeyCommand command,
        CancellationToken cancellationToken = default)
    {
        if (command.DeviceKind != DeviceKind.Full)
        {
            MosaicMetrics.AgentDeviceRefused("content-key-creation");

            return Failure(VaultMessages.AgentDeviceCannotCreateKey);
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

        var version = await envelopes.Query()
            .Where(x => x.AccountId == id)
            .Select(x => (int?)x.VaultKeyVersion)
            .MaxAsync(cancellationToken);

        if (version is null)
        {
            return Failure(VaultMessages.VaultNotFound);
        }

        CreateContentKeyCommandValidator.TryRead(command, out var key);

        if (await HeldAsync(id, key, cancellationToken) is { } held)
        {
            return held;
        }

        if (command.VaultKeyVersion is { } wrappedBy && wrappedBy != version)
        {
            logger.LogInformation("Refused a content key: it is wrapped by a vault key replaced since");

            return Failure(VaultMessages.VaultKeyVersionChanged);
        }

        var caller = await KeyReplacementAccess.CallerAsync(devices, command.AccountId, command.DeviceId,
            CancellationToken.None);
        var now = clock.GetUtcNow();

        if (command.Replaces is not null)
        {
            return await ReplaceAsync(command, id, key, caller, now);
        }

        if (await KeyReplacementAccess.HeldElsewhereAsync(claims, id, caller?.DeviceId, now, CancellationToken.None))
        {
            logger.LogInformation("Refused a content key: another device is replacing the vault's keys");

            return Failure(VaultMessages.KeyReplacementHeldElsewhere);
        }

        // Not with the request's token: a key that is being stored is stored, even if the device stops waiting.
        var created = await contentKeys.CreateAsync(ContentKey.Of(id, key), CancellationToken.None);

        if (created.Success)
        {
            logger.LogInformation("Stored a project's content key");

            return Stored(true);
        }

        // Another try of the same key, or another key under its identifier, was stored between the check and the write.
        if (created.Errors.Contains(RelationalErrors.UniqueViolationMessage)
            && await HeldAsync(id, key, CancellationToken.None) is { } raced)
        {
            return raced;
        }

        logger.LogError("Could not store a project's content key: {Errors}", created.Errors);

        return Failure(VaultMessages.ContentKeyUnavailable);
    }

    /// <summary>
    ///     Stores <paramref name="key" /> as the successor of the project key the command names (UC-59 step 3), and marks
    ///     that key replaced, in one transaction.
    /// </summary>
    private async Task<DataOutput<CreateContentKeyCommandOutput?>> ReplaceAsync(CreateContentKeyCommand command,
        long accountId, WrappedContentKey key, KeyReplacementCaller? caller, DateTimeOffset now)
    {
        if (caller is null || !await KeyReplacementAccess.HoldsClaimAsync(claims, caller, now, CancellationToken.None))
        {
            return Failure(VaultMessages.KeyReplacementNotClaimed);
        }

        CreateContentKeyCommandValidator.TryReadReplaced(command, out var replacedId);

        var replaced = await contentKeys.Query()
            .FirstOrDefaultAsync(x => x.AccountId == accountId && x.PublicId == replacedId, CancellationToken.None);
        var due = replaced is not null && await pending.Query()
            .AnyAsync(x => x.AccountId == accountId && x.ContentKeyId == replaced.Id, CancellationToken.None);
        var vaultKeyDue = await pending.Query()
            .AnyAsync(x => x.AccountId == accountId && x.ContentKeyId == null, CancellationToken.None);

        // The keys a removed full device held are replaced with the vault key, in one operation.
        if (replaced is not { IsCurrent: true, Kind: ContentKeyKind.Project } || !due || vaultKeyDue)
        {
            logger.LogInformation("Refused a content key's successor: the key it replaces is not due");

            return Failure(VaultMessages.ContentKeyNotDue);
        }

        string[] failed = [];
        var successor = ContentKey.Of(accountId, key);
        successor.ReplacesId = replaced.Id;

        var saved = await unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            replaced.ReplacedAt = now;
            var marked = await contentKeys.UpdateAsync(replaced, CancellationToken.None);
            var created = marked.Success ? await contentKeys.CreateAsync(successor, CancellationToken.None) : null;

            if (!marked.Success || created is { Success: false })
            {
                failed = [.. marked.Errors, .. created?.Errors ?? []];

                throw new KeyNotStoredException();
            }
        }, CancellationToken.None);

        if (saved.Success)
        {
            logger.LogInformation("Stored the successor of a project's content key");

            var version = await envelopes.Query().Where(x => x.AccountId == accountId)
                .Select(x => x.VaultKeyVersion).MaxAsync(CancellationToken.None);
            await liveConnections.KeysChangedAsync(command.AccountId, version, CancellationToken.None);

            return Stored(true);
        }

        // Another successor, or another key under this identifier, was stored between the check and the write.
        if ((failed.Contains(RelationalErrors.UniqueViolationMessage) || failed.Contains(RelationalErrors.ConcurrencyMessage))
            && await HeldAsync(accountId, key, CancellationToken.None) is { } raced)
        {
            return raced;
        }

        if (failed.Contains(RelationalErrors.UniqueViolationMessage))
        {
            return Failure(VaultMessages.ContentKeyNotDue);
        }

        logger.LogError("Could not store a content key's successor: {Errors}", failed.Length > 0 ? failed : saved.Errors);

        return Failure(VaultMessages.ContentKeyUnavailable);
    }

    /// <summary>
    ///     The answer when the account already holds a key under <paramref name="key" />'s identifier: stored, when it is the
    ///     same key, else a conflict; null when it holds none.
    /// </summary>
    private async Task<DataOutput<CreateContentKeyCommandOutput?>?> HeldAsync(long accountId, WrappedContentKey key,
        CancellationToken cancellationToken)
    {
        var held = await contentKeys.Query()
            .Where(x => x.AccountId == accountId && x.PublicId == key.PublicId)
            .Select(x => new { x.Kind, x.WrappedKey })
            .FirstOrDefaultAsync(cancellationToken);

        if (held is null)
        {
            return null;
        }

        if (held.Kind == key.Kind && held.WrappedKey.AsSpan().SequenceEqual(key.WrappedKey))
        {
            return Stored(false);
        }

        logger.LogWarning("Refused a content key: the account holds another key under its identifier");

        return Failure(VaultMessages.ContentKeyTaken);
    }

    private static DataOutput<CreateContentKeyCommandOutput?> Stored(bool created) =>
        DataOutput<CreateContentKeyCommandOutput?>.New
            .WithData(new CreateContentKeyCommandOutput { Created = created })
            .WithMessage(created ? VaultMessages.ContentKeyCreated : VaultMessages.ContentKeyAlreadyStored);

    private static DataOutput<CreateContentKeyCommandOutput?> Failure(params string[] errors) =>
        DataOutput<CreateContentKeyCommandOutput?>.New.WithErrors(errors);

    /// <summary>Thrown inside the transaction so it rolls back.</summary>
    private sealed class KeyNotStoredException : Exception;
}
