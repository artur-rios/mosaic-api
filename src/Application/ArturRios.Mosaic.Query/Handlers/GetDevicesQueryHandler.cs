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
///     due to be replaced (step 4), and the device replacing them now, if any (UC-59).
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
///     <para>
///         With them come the removed signers (UC-15 AF-08): each device off the list that signed an item's current
///         revision, with its signing key and the last revision number its signature is accepted for, so an item last
///         written by a device removed since stays readable while anything numbered after the removal is rejected. A
///         removal records that number in its transaction (<see cref="Device.RemovedAtRevision" />); a session that ended
///         otherwise, or before the number was recorded, is bounded by the last current revision the device signed, which
///         the server accepted while its session was live. Every device gets them, an agent device included: they are
///         public keys, which it checks its projects' items with.
///     </para>
/// </remarks>
public class GetDevicesQueryHandler(
    IAsyncReadOnlyRepository<Device, long> devices,
    IAsyncReadOnlyRepository<PendingKeyReplacement, long> pending,
    IAsyncReadOnlyRepository<Item, long> items,
    IAsyncReadOnlyRepository<FormerDevice, long> formerDevices,
    IAsyncReadOnlyRepository<KeyReplacementClaim, long> claims,
    TimeProvider clock)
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

        var removedSigners = await RemovedSignersAsync(query.AccountId, cancellationToken);

        // The previous remote's devices (UC-55): public keys, which every device checks signatures with.
        var former = await formerDevices.Query()
            .Where(x => x.Account.PublicId == query.AccountId)
            .OrderBy(x => x.PublicId)
            .Select(x => new FormerDeviceOutput
            {
                Id = x.PublicId,
                Kind = x.Kind.ToString(),
                Name = x.Name,
                SigningPublicKey = Convert.ToBase64String(x.SigningPublicKey)
            })
            .ToListAsync(cancellationToken);

        KeyReplacementOutput? keyReplacement = null;

        if (full)
        {
            var due = await pending.Query()
                .Include(x => x.ContentKey)
                .Where(x => x.Account.PublicId == query.AccountId)
                .ToListAsync(cancellationToken);

            // The replacement under way (UC-59), while its holder's claim lasts: the other full devices wait for it.
            var now = clock.GetUtcNow();
            var claim = await claims.Query()
                .Where(x => x.Account.PublicId == query.AccountId && x.ExpiresAt > now)
                .Select(x => new KeyReplacementClaimOutput(x.Device.PublicId, x.Device.Name, x.ExpiresAt))
                .FirstOrDefaultAsync(cancellationToken);

            keyReplacement = KeyReplacementOutput.Of(due, claim);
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
                KeyReplacement = keyReplacement,
                RemovedSigners = removedSigners,
                FormerDevices = former
            })
            .WithMessage(DeviceMessages.DevicesRead);
    }

    private async Task<List<RemovedSignerOutput>> RemovedSignersAsync(Guid accountId,
        CancellationToken cancellationToken)
    {
        var ended = await devices.Query()
            .Where(x => x.Account.PublicId == accountId && x.Session.EndedAt != null)
            .Select(x => new { x.Id, x.PublicId, x.Kind, x.SigningPublicKey, x.RemovedAtRevision })
            .ToListAsync(cancellationToken);

        if (ended.Count == 0)
        {
            return [];
        }

        var ids = ended.Select(x => x.Id).ToList();
        var lastSigned = await items.Query()
            .Where(x => x.Account.PublicId == accountId && x.DeletedAt == null && ids.Contains(x.Revision.DeviceId))
            .GroupBy(x => x.Revision.DeviceId)
            .Select(x => new { DeviceId = x.Key, Last = x.Max(item => item.CurrentRevision) })
            .ToDictionaryAsync(x => x.DeviceId, x => x.Last, cancellationToken);

        return
        [
            .. ended
                .Where(x => lastSigned.ContainsKey(x.Id))
                .Select(x => new RemovedSignerOutput
                {
                    Id = x.PublicId,
                    Kind = x.Kind.ToString(),
                    SigningPublicKey = Convert.ToBase64String(x.SigningPublicKey),
                    RemovedAtRevision = x.RemovedAtRevision ?? lastSigned[x.Id]
                })
                .OrderBy(x => x.RemovedAtRevision)
                .ThenBy(x => x.Id)
        ];
    }
}
