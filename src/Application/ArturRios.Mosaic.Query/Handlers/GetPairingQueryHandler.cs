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
///     Reads a pairing for the device that opened it (UC-11 step 4): whether a device asked, and which, so the User sees
///     its name and kind before approving, and the device seals the keys to its encryption public key.
/// </summary>
/// <remarks>
///     To any other device, of this account or another, it does not exist; an agent device may not pair (System
///     Requirements Document §7). Its hashes and sealed keys are never answered.
/// </remarks>
public class GetPairingQueryHandler(
    IAsyncReadOnlyRepository<Pairing, long> pairings,
    TimeProvider clock)
    : IQueryHandlerAsync<GetPairingQuery, PairingQueryOutput>
{
    public async Task<DataOutput<PairingQueryOutput?>> HandleAsync(GetPairingQuery query,
        CancellationToken cancellationToken = default)
    {
        var output = DataOutput<PairingQueryOutput?>.New;

        if (query.CallerKind != DeviceKind.Full)
        {
            MosaicMetrics.AgentDeviceRefused("pairing");

            return output.WithError(PairingMessages.AgentDeviceCannotPair);
        }

        var pairing = await pairings.Query()
            .Include(x => x.Keys)
            .FirstOrDefaultAsync(x => x.PublicId == query.PairingId
                                      && x.CreatorDevice.PublicId == query.DeviceId
                                      && x.Account.PublicId == query.AccountId, cancellationToken);

        if (pairing is null)
        {
            return output.WithError(PairingMessages.PairingNotFound);
        }

        var status = pairing.StatusAt(clock.GetUtcNow());
        var requested = pairing.RequesterEncryptionPublicKey is not null && status != PairingStatus.Claimed;

        return output
            .WithData(new PairingQueryOutput
            {
                PairingId = pairing.PublicId,
                Status = status.ToString(),
                DeviceKind = pairing.DeviceKind.ToString(),
                ContentKeyIds =
                [
                    .. pairing.Keys.Where(key => key.ContentKeyPublicId is not null)
                        .Select(key => key.ContentKeyPublicId!.Value).Order()
                ],
                ExpiresAt = pairing.ExpiresAt,
                Requester = requested
                    ? new PairingRequesterOutput
                    {
                        Name = pairing.RequesterDeviceName ?? pairing.RequesterPlatform.ToString()!,
                        Platform = pairing.RequesterPlatform.ToString()!,
                        Client = pairing.RequesterClient.ToString()!,
                        EncryptionPublicKey = Convert.ToBase64String(pairing.RequesterEncryptionPublicKey!),
                        SigningPublicKey = Convert.ToBase64String(pairing.RequesterSigningPublicKey!)
                    }
                    : null
            })
            .WithMessage(PairingMessages.PairingRead);
    }
}
