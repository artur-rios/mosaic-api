using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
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
///     <para>The server cannot read what it stores, and never logs it (FR-VK-14, NFR-10).</para>
/// </remarks>
public class CreateContentKeyCommandHandler(
    IAsyncReadOnlyRepository<Account, long> accounts,
    IAsyncReadOnlyRepository<VaultEnvelope, long> envelopes,
    IAsyncRepository<ContentKey, long> contentKeys,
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

        if (!await envelopes.Query().AnyAsync(x => x.AccountId == id, cancellationToken))
        {
            return Failure(VaultMessages.VaultNotFound);
        }

        CreateContentKeyCommandValidator.TryRead(command, out var key);

        if (await HeldAsync(id, key, cancellationToken) is { } held)
        {
            return held;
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
}
