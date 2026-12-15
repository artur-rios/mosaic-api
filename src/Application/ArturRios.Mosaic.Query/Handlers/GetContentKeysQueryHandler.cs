using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mediator.Query.Interfaces;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;

namespace ArturRios.Mosaic.Query.Handlers;

/// <summary>
///     Returns the calling device's vault content keys (UC-10 step 3, FR-VK-15): every current key, wrapped by the vault
///     key, which the device unwraps once it has opened the passphrase envelope. A retired key (UC-59) encrypts no item
///     and is left out; a key a replacement stored names the key it replaces, so every device re-encrypts with it what the
///     old one encrypts. With them, the vault key's version, which tells a device holding an older vault key to open the
///     new one sealed to it.
/// </summary>
/// <remarks>
///     <para>
///         Only full devices receive the keys wrapped by the vault key (System Requirements Document §5.3, §7): an agent
///         device, which may read only the keys sealed to it, gets none of them. Every device also receives the keys
///         sealed to it when it was paired (UC-11): its own, never another device's.
///     </para>
///     <para>Nothing is logged: the keys are encrypted, but still the vault's (NFR-10).</para>
/// </remarks>
public class GetContentKeysQueryHandler(
    IAsyncReadOnlyRepository<Account, long> accounts,
    IAsyncReadOnlyRepository<ContentKey, long> contentKeys,
    IAsyncReadOnlyRepository<DeviceKeyGrant, long> grants)
    : IQueryHandlerAsync<GetContentKeysQuery, ContentKeysQueryOutput>
{
    public async Task<DataOutput<ContentKeysQueryOutput?>> HandleAsync(GetContentKeysQuery query,
        CancellationToken cancellationToken = default)
    {
        var output = DataOutput<ContentKeysQueryOutput?>.New;

        var account = await accounts.Query()
            .Where(x => x.PublicId == query.AccountId)
            .Select(x => new
            {
                x.Id,
                x.VaultDeletedAt,
                Version = x.VaultEnvelopes.Select(envelope => (int?)envelope.VaultKeyVersion).Max()
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (account is null)
        {
            return output.WithError(AccountMessages.AccountNotFound);
        }

        // Deleted after its subscription ended (UC-76 step 3): no key to read, for a full device or an agent device, until
        // a device uploads the vault again; an agent device is not told its projects were taken away.
        if (account.VaultDeletedAt is { } deletedAt)
        {
            return output.WithData(new ContentKeysQueryOutput { VaultDeletedAt = deletedAt })
                .WithError(VaultMessages.VaultDeleted);
        }

        var id = account.Id;
        var version = account.Version ?? 0;

        var sealedKeys = await grants.Query()
            .Where(x => x.Device.PublicId == query.DeviceId && x.Device.AccountId == id)
            .Select(x => new
            {
                x.Kind,
                ContentKeyId = x.ContentKey == null ? (Guid?)null : x.ContentKey.PublicId,
                ContentKeyKind = x.ContentKey == null ? (ContentKeyKind?)null : x.ContentKey.Kind,
                Replaces = x.ContentKey == null || x.ContentKey.Replaces == null
                    ? (Guid?)null
                    : x.ContentKey.Replaces.PublicId,
                x.SealedKey
            })
            .ToListAsync(cancellationToken);

        List<SealedKeyGrantOutput> sealedOutputs =
        [
            .. sealedKeys.OrderBy(x => x.ContentKeyId).Select(x => new SealedKeyGrantOutput
            {
                Kind = x.Kind.ToString(),
                ContentKeyId = x.ContentKeyId,
                ContentKeyKind = x.ContentKeyKind?.ToString(),
                Replaces = x.Replaces,
                SealedKey = Convert.ToBase64String(x.SealedKey)
            })
        ];

        if (query.DeviceKind != DeviceKind.Full)
        {
            return output.WithData(new ContentKeysQueryOutput { VaultKeyVersion = version, SealedKeys = sealedOutputs })
                .WithMessage(VaultMessages.ContentKeysRead);
        }

        var keys = await contentKeys.Query()
            .Where(x => x.AccountId == id && x.RetiredAt == null)
            .OrderBy(x => x.PublicId)
            .Select(x => new
            {
                x.PublicId,
                x.Kind,
                x.WrappedKey,
                Replaces = x.Replaces == null ? (Guid?)null : x.Replaces.PublicId
            })
            .ToListAsync(cancellationToken);

        return output
            .WithData(new ContentKeysQueryOutput
            {
                ContentKeys =
                [
                    .. keys.Select(x => new ContentKeyOutput
                    {
                        Id = x.PublicId,
                        Kind = x.Kind.ToString(),
                        WrappedKey = Convert.ToBase64String(x.WrappedKey),
                        Replaces = x.Replaces
                    })
                ],
                VaultKeyVersion = version,
                SealedKeys = sealedOutputs
            })
            .WithMessage(VaultMessages.ContentKeysRead);
    }
}
