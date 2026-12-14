using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mediator.Query.Interfaces;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;

namespace ArturRios.Mosaic.Query.Handlers;

/// <summary>
///     Returns the calling device's vault envelopes (UC-10 step 2, FR-VK-07), which the device opens with the passphrase,
///     or later with the recovery key (UC-13), on the device. Only the account's own full devices read them: an agent
///     device never receives the vault key, so it is refused (System Requirements Document §7). An account without a
///     vault has none: the device creates it (UC-09).
/// </summary>
/// <remarks>Nothing is logged: the envelopes are the vault key, encrypted (NFR-10).</remarks>
public class GetVaultQueryHandler(
    IAsyncReadOnlyRepository<Account, long> accounts,
    IAsyncReadOnlyRepository<VaultEnvelope, long> envelopes)
    : IQueryHandlerAsync<GetVaultQuery, VaultQueryOutput>
{
    public async Task<DataOutput<VaultQueryOutput?>> HandleAsync(GetVaultQuery query,
        CancellationToken cancellationToken = default)
    {
        var output = DataOutput<VaultQueryOutput?>.New;

        if (query.DeviceKind != DeviceKind.Full)
        {
            MosaicMetrics.AgentDeviceRefused("vault-envelopes");

            return output.WithError(VaultMessages.AgentDeviceCannotReadVault);
        }

        var accountId = await accounts.Query()
            .Where(x => x.PublicId == query.AccountId)
            .Select(x => (long?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (accountId is not { } id)
        {
            return output.WithError(AccountMessages.AccountNotFound);
        }

        var stored = await envelopes.Query()
            .Where(x => x.AccountId == id)
            .ToListAsync(cancellationToken);
        var passphrase = stored.FirstOrDefault(x => x.Kind == VaultEnvelopeKind.Passphrase);
        var recovery = stored.FirstOrDefault(x => x.Kind == VaultEnvelopeKind.Recovery);

        // A vault is both envelopes or none (UC-09 stores them in one transaction).
        if (passphrase is null || recovery is null)
        {
            return output.WithError(VaultMessages.VaultNotFound);
        }

        return output
            .WithData(new VaultQueryOutput
            {
                PassphraseEnvelope = Envelope(passphrase),
                RecoveryEnvelope = Envelope(recovery),
                VaultKeyVersion = passphrase.VaultKeyVersion
            })
            .WithMessage(VaultMessages.VaultRead);
    }

    private static VaultEnvelopeOutput Envelope(VaultEnvelope envelope) => new()
    {
        WrappedKey = Convert.ToBase64String(envelope.WrappedKey),
        Salt = Convert.ToBase64String(envelope.Salt),
        OpsLimit = envelope.OpsLimit,
        MemLimit = envelope.MemLimit
    };
}
