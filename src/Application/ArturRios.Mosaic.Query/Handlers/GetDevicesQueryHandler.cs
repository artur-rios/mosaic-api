using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mediator.Query.Interfaces;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Shared.Devices;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;

namespace ArturRios.Mosaic.Query.Handlers;

/// <summary>
///     Lists the calling device's account's devices (UC-14 step 1, FR-DV-01, FR-DV-05): each device whose session has not
///     ended, with its name, platform, client, kind, an agent device's projects, sign-in date and last activity, the
///     calling device marked, and its public keys. With them, for a full device, the keys removed devices held that are
///     due to be replaced (step 4).
/// </summary>
/// <remarks>
///     <para>
///         A device whose session ended is off the list: it signed out, was removed, or was found ended at renewal, and
///         a device that signs in again is a new one. A device whose renewal token expired unused stays: it may still
///         hold the vault's keys, so it is one to remove.
///     </para>
///     <para>
///         An agent device may list the devices (System Requirements Document §7), whose public keys it checks
///         signatures with, but learns no other device's projects and no key replacement: those are the full devices'.
///         An agent device's projects are the identifiers of the content keys sealed to it (§4.5) until projects exist.
///     </para>
/// </remarks>
public class GetDevicesQueryHandler(
    IAsyncReadOnlyRepository<Device, long> devices,
    IAsyncReadOnlyRepository<PendingKeyReplacement, long> pending)
    : IQueryHandlerAsync<GetDevicesQuery, DevicesQueryOutput>
{
    public async Task<DataOutput<DevicesQueryOutput?>> HandleAsync(GetDevicesQuery query,
        CancellationToken cancellationToken = default)
    {
        var full = query.DeviceKind == DeviceKind.Full;

        var listed = await devices.Query()
            .Where(x => x.Account.PublicId == query.AccountId && x.Session.EndedAt == null)
            .Select(x => new
            {
                x.PublicId,
                x.Name,
                x.Platform,
                x.Client,
                x.Kind,
                x.SignedInAt,
                x.LastActiveAt,
                x.EncryptionPublicKey,
                x.SigningPublicKey,
                Projects = x.KeyGrants
                    .Where(grant => grant.Kind == DeviceKeyGrantKind.ContentKey && grant.ContentKey != null)
                    .Select(grant => grant.ContentKey!.PublicId)
                    .ToList()
            })
            .ToListAsync(cancellationToken);

        KeyReplacementOutput? keyReplacement = null;

        if (full)
        {
            var due = await pending.Query()
                .Include(x => x.ContentKey)
                .Where(x => x.Account.PublicId == query.AccountId)
                .ToListAsync(cancellationToken);

            keyReplacement = KeyReplacementOutput.Of(due);
        }

        return DataOutput<DevicesQueryOutput?>.New
            .WithData(new DevicesQueryOutput
            {
                Devices =
                [
                    .. listed
                        .OrderBy(x => x.SignedInAt)
                        .ThenBy(x => x.PublicId)
                        .Select(x =>
                        {
                            var current = x.PublicId == query.DeviceId;

                            return new DeviceOutput
                            {
                                Id = x.PublicId,
                                Name = x.Name,
                                Platform = x.Platform.ToString(),
                                Client = x.Client.ToString(),
                                Kind = x.Kind.ToString(),
                                Projects = x.Kind == DeviceKind.Agent && (full || current)
                                    ? [.. x.Projects.Order()]
                                    : null,
                                SignedInAt = x.SignedInAt,
                                LastActiveAt = x.LastActiveAt,
                                Current = current,
                                EncryptionPublicKey = Convert.ToBase64String(x.EncryptionPublicKey),
                                SigningPublicKey = Convert.ToBase64String(x.SigningPublicKey)
                            };
                        })
                ],
                KeyReplacement = keyReplacement
            })
            .WithMessage(DeviceMessages.DevicesRead);
    }
}
