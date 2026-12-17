using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Command.Validators;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Sync;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Mosaic.Shared.Storage;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     Stores an item's revision a device uploaded (UC-15 step 3): checks its base (FR-SY-01, FR-SY-02), the device's
///     rights (FR-SY-22), the account's subscription (FR-BL-02), the item limit (FR-SY-13) and the quota (FR-SY-14),
///     stores the content as the item's only revision (FR-SY-12) with the account's next revision number (FR-SY-09), and
///     announces <c>ItemsChanged</c> to the devices that may receive it (FR-SY-10).
/// </summary>
/// <remarks>
///     <para>
///         The content is written to the storage volume first, under a new random key, while it is counted against the
///         item limit, so a large file never holds the database; a refusal or a failed save deletes it, and a saved
///         revision deletes the content it replaced. What the checks can decide before reading the content (the base,
///         the rights, an announced length past the limits) is decided first.
///     </para>
///     <para>
///         Uploads of one account are saved one after the other: the account's next revision number is a concurrency
///         token, so of two uploads saving at once the second fails, is read again and numbered after the first, up to
///         <see cref="SaveAttempts" /> times. Its base may be stale by then, which answers it as AF-01. Two devices
///         creating the same item at once fail the second on the item's unique index, which answers it the same way.
///         Revisions are therefore saved in their numbers' order, which the change feed relies on.
///     </para>
///     <para>
///         Nothing the device sent is logged: not its content, its signature, its identifiers or its sizes (NFR-10). The
///         log says what was decided, in fixed words.
///     </para>
/// </remarks>
public class UploadItemCommandHandler(
    IAsyncRepository<Account, long> accounts,
    IAsyncRepository<Item, long> items,
    IAsyncReadOnlyRepository<ContentKey, long> contentKeys,
    IAsyncReadOnlyRepository<Device, long> devices,
    IAsyncReadOnlyRepository<DeviceKeyGrant, long> grants,
    IContentStorage storage,
    IUploadAllowance allowances,
    ILiveConnections liveConnections,
    TimeProvider clock,
    ILogger<UploadItemCommandHandler> logger)
    : ICommandHandlerAsync<UploadItemCommand, UploadItemCommandOutput>
{
    /// <summary>How many times a revision is saved while other uploads of the account keep saving first.</summary>
    public const int SaveAttempts = 5;

    private static readonly UploadItemCommandValidator s_validator = new();

    public async Task<DataOutput<UploadItemCommandOutput?>> HandleAsync(UploadItemCommand command,
        CancellationToken cancellationToken = default)
    {
        var validation = await s_validator.ValidateAsync(command, cancellationToken);

        if (!validation.IsValid)
        {
            return Failure(new UploadItemCommandOutput { Id = command.ItemId },
                [.. validation.Errors.Select(error => error.ErrorMessage).Distinct()]);
        }

        UploadItemCommandValidator.TryReadSignature(command.Signature, out var signature);

        // Not with the request's token from here on: an upload that has begun is stored or refused as one unit.
        var account = await accounts.Query()
            .FirstOrDefaultAsync(x => x.PublicId == command.AccountId, CancellationToken.None);

        if (account is null)
        {
            return Failure(new UploadItemCommandOutput { Id = command.ItemId }, AccountMessages.AccountNotFound);
        }

        var allowance = await allowances.ForAccountAsync(command.AccountId, CancellationToken.None);
        var limits = new StorageLimits(allowance.ItemBytes, allowance.QuotaBytes);

        if (allowance.PaymentOverdue)
        {
            logger.LogInformation("Refused an upload: a payment of the account's subscription is overdue");
            MosaicMetrics.Upload("payment-overdue");

            return Failure(Answer(command, allowance), ItemMessages.PaymentOverdue);
        }

        if (!allowance.SubscriptionActive)
        {
            logger.LogInformation("Refused an upload: the account has no active subscription");
            MosaicMetrics.Upload("subscription-required");

            return Failure(Answer(command, allowance), ItemMessages.SubscriptionRequired);
        }

        if (command.ContentLength is { } announced && !limits.ItemFits(announced))
        {
            return ItemTooLarge(command, allowance, announced);
        }

        // A replaced key (UC-59) takes no new revision: the device re-encrypts with its successor, so the old key, once
        // nothing it encrypts is left, is retired without a revision naming it arriving after the check.
        var key = await contentKeys.Query()
            .FirstOrDefaultAsync(x => x.AccountId == account.Id && x.PublicId == command.ContentKeyId
                                                             && x.RetiredAt == null && x.ReplacedAt == null,
                CancellationToken.None);

        if (key is null)
        {
            logger.LogInformation("Refused an upload: the vault has no such content key");

            return Failure(Answer(command, allowance), ItemMessages.ContentKeyUnknown);
        }

        var device = await devices.Query()
            .FirstAsync(x => x.AccountId == account.Id && x.PublicId == command.DeviceId, CancellationToken.None);

        HashSet<long> projects = [];

        if (command.DeviceKind == DeviceKind.Agent)
        {
            projects = [.. await grants.Query()
                .Where(x => x.DeviceId == device.Id && x.Kind == DeviceKeyGrantKind.ContentKey && x.ContentKeyId != null)
                .Select(x => x.ContentKeyId!.Value)
                .ToListAsync(CancellationToken.None)];
        }

        var current = await CurrentAsync(account.Id, command.ItemId);

        if (Check(command, allowance, limits, account, current, key, projects, command.ContentLength) is { } refused)
        {
            return refused;
        }

        var storageKey = $"items/{command.AccountId:N}/{Guid.NewGuid():N}";
        long size;

        try
        {
            size = await WriteAsync(storageKey, command.Content!, limits.ItemBytes);
        }
        catch (ItemLimitExceededException)
        {
            await DiscardAsync(storageKey);

            return ItemTooLarge(command, allowance, null);
        }

        return await StoreAsync(command, allowance, limits, account, key, device, projects, signature, storageKey, size);
    }

    /// <summary>Saves the revision, reading the account and the item again after another upload saved first.</summary>
    private async Task<DataOutput<UploadItemCommandOutput?>> StoreAsync(UploadItemCommand command,
        UploadAllowance allowance, StorageLimits limits, Account account, ContentKey key, Device device,
        IReadOnlySet<long> projects, byte[] signature, string storageKey, long size)
    {
        for (var attempt = 1; attempt <= SaveAttempts; attempt++)
        {
            if (attempt > 1)
            {
                // A failed save lets go of what it changed, the account included, while the key and the device still
                // point at that instance: all three are read again, so the next save holds only current instances.
                account = await accounts.Query()
                    .FirstAsync(x => x.PublicId == command.AccountId, CancellationToken.None);
                var accountId = account.Id;
                key = await contentKeys.Query()
                    .FirstAsync(x => x.AccountId == accountId && x.Id == key.Id, CancellationToken.None);
                device = await devices.Query()
                    .FirstAsync(x => x.AccountId == accountId && x.Id == device.Id, CancellationToken.None);
            }

            var current = await CurrentAsync(account.Id, command.ItemId);

            if (Check(command, allowance, limits, account, current, key, projects, size) is { } refused)
            {
                await DiscardAsync(storageKey);

                return refused;
            }

            var undo = Undo.Of(account, current);
            var stored = account.StoreRevision(current,
                new NewRevision(command.ItemId, command.BaseRevision, key, device, signature, storageKey, size,
                    command.TrashedAt), clock.GetUtcNow());

            var saved = current is null
                ? (await items.CreateAsync(stored.Item, CancellationToken.None)).Errors
                : (await items.UpdateAsync(stored.Item, CancellationToken.None)).Errors;

            if (saved.Count == 0)
            {
                return await StoredAsync(command, account, stored, size);
            }

            undo.Apply(stored.Item);

            if (!saved.Contains(RelationalErrors.ConcurrencyMessage) && !saved.Contains(RelationalErrors.UniqueViolationMessage))
            {
                logger.LogError("Could not save an item's revision: {Errors}", saved);

                break;
            }

            logger.LogWarning("Another upload of the account was saved first; reading it again");
        }

        await DiscardAsync(storageKey);
        MosaicMetrics.Upload("unavailable");

        return Failure(new UploadItemCommandOutput { Id = command.ItemId }, ItemMessages.UploadUnavailable);
    }

    private async Task<DataOutput<UploadItemCommandOutput?>> StoredAsync(UploadItemCommand command, Account account,
        StoredRevision stored, long size)
    {
        if (stored.ReplacedStorageKey is { } replaced)
        {
            await DiscardAsync(replaced);
        }

        logger.LogInformation("Stored a revision of {Which} item", stored.ReplacedStorageKey is null ? "a new" : "an");
        MosaicMetrics.Upload("stored");

        var keyId = stored.Item.ContentKeyId;
        var agents = await devices.Query()
            .Where(x => x.AccountId == account.Id && x.Kind == DeviceKind.Agent && x.PublicId != command.DeviceId
                        && x.Session.EndedAt == null
                        && x.KeyGrants.Any(grant => grant.ContentKeyId == keyId))
            .Select(x => x.PublicId)
            .ToListAsync(CancellationToken.None);

        await liveConnections.ItemsChangedAsync(command.AccountId, command.DeviceId,
            new ItemChange(command.ItemId, stored.Number), agents, CancellationToken.None);

        return DataOutput<UploadItemCommandOutput?>.New
            .WithData(new UploadItemCommandOutput { Id = command.ItemId, Revision = stored.Number, Size = size })
            .WithMessage(ItemMessages.RevisionStored);
    }

    /// <summary>
    ///     What refuses the upload before it is stored, in order: an item deleted permanently (UC-52), a stale base (AF-01),
    ///     an agent device's rights (AF-09), the quota (AF-04) for a content of <paramref name="size" /> bytes when it is
    ///     known; <see langword="null" /> when nothing does.
    /// </summary>
    private DataOutput<UploadItemCommandOutput?>? Check(UploadItemCommand command, UploadAllowance allowance,
        StorageLimits limits, Account account, Item? current, ContentKey key, IReadOnlySet<long> projects, long? size)
    {
        if (current?.DeletedAt is not null)
        {
            // Deleted for good on another device's request or by the purge: the device drops its copy (UC-52 step 3).
            logger.LogInformation("Refused an upload over an item deleted permanently");
            MosaicMetrics.Upload("deleted");

            return Failure(Answer(command, allowance), ItemMessages.ItemDeleted);
        }

        if (!ItemRevisions.IsCurrentBase(current, command.BaseRevision))
        {
            logger.LogInformation("Refused an upload on a stale base revision");
            MosaicMetrics.Upload("conflict");

            return Failure(new UploadItemCommandOutput
            {
                Id = command.ItemId,
                CurrentRevision = current?.CurrentRevision,
                PaymentsEnabled = allowance.PaymentsEnabled
            }, ItemMessages.RevisionStale);
        }

        switch (AgentDeviceRules.CheckUpload(command.DeviceKind, projects, current, key.Id, command.TrashedAt))
        {
            case AgentRefusal.OutsideProjects:
                logger.LogInformation("Refused an agent device's upload outside its projects");
                MosaicMetrics.AgentDeviceRefused("item-upload");

                return Failure(Answer(command, allowance), ItemMessages.AgentDeviceOutsideProjects);
            case AgentRefusal.Deletion:
                logger.LogInformation("Refused an agent device's deletion");
                MosaicMetrics.AgentDeviceRefused("item-deletion");

                return Failure(Answer(command, allowance), ItemMessages.AgentDeviceCannotDelete);
        }

        if (size is { } known && !limits.QuotaFits(account.StoredBytes, current?.Size ?? 0, known))
        {
            logger.LogInformation("Refused an upload past the account's quota");
            MosaicMetrics.Upload("quota-exceeded");

            return Failure(new UploadItemCommandOutput
            {
                Id = command.ItemId,
                Size = known,
                StoredBytes = account.StoredBytes,
                QuotaBytes = limits.QuotaBytes,
                PaymentsEnabled = allowance.PaymentsEnabled
            }, ItemMessages.QuotaExceeded);
        }

        return null;
    }

    private DataOutput<UploadItemCommandOutput?> ItemTooLarge(UploadItemCommand command, UploadAllowance allowance,
        long? size)
    {
        logger.LogInformation("Refused an upload larger than the item limit");
        MosaicMetrics.Upload("item-too-large");

        return Failure(new UploadItemCommandOutput
        {
            Id = command.ItemId,
            Size = size,
            ItemBytes = allowance.ItemBytes,
            PaymentsEnabled = allowance.PaymentsEnabled
        }, ItemMessages.ItemTooLarge);
    }

    private Task<Item?> CurrentAsync(long accountId, Guid itemId) =>
        items.Query()
            .Include(x => x.Revision)
            .FirstOrDefaultAsync(x => x.AccountId == accountId && x.PublicId == itemId, CancellationToken.None);

    /// <summary>Writes the content, counting it; <see cref="ItemLimitExceededException" /> once it passes <paramref name="limit" />.</summary>
    private async Task<long> WriteAsync(string storageKey, Stream content, long? limit)
    {
        var counted = new CountingStream(content, limit);
        await storage.WriteAsync(storageKey, counted, CancellationToken.None);

        return counted.Count;
    }

    /// <summary>Deletes a content no revision names, or no longer names; a failure leaves an unnamed, encrypted file.</summary>
    private async Task DiscardAsync(string storageKey)
    {
        try
        {
            await storage.DeleteAsync(storageKey, CancellationToken.None);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            logger.LogWarning("Could not delete a content no revision names ({Failure})", exception.GetType().Name);
        }
    }

    private static UploadItemCommandOutput Answer(UploadItemCommand command, UploadAllowance allowance) =>
        new() { Id = command.ItemId, PaymentsEnabled = allowance.PaymentsEnabled };

    private static DataOutput<UploadItemCommandOutput?> Failure(UploadItemCommandOutput data, params string[] errors) =>
        DataOutput<UploadItemCommandOutput?>.New.WithData(data).WithErrors(errors);

    /// <summary>What a failed save puts back, so the account and the item are read as they were before it.</summary>
    private sealed record Undo(Account Account, long NextRevision, long StoredBytes, Item? Current, Item? Before,
        Revision? RevisionBefore)
    {
        public static Undo Of(Account account, Item? current) => new(account, account.NextRevision, account.StoredBytes,
            current, current is null ? null : Copy(current), current?.Revision is null ? null : Copy(current.Revision));

        public void Apply(Item stored)
        {
            Account.NextRevision = NextRevision;
            Account.StoredBytes = StoredBytes;

            if (Current is null || Before is null)
            {
                Account.Items.Remove(stored);

                return;
            }

            Current.ContentKey = Before.ContentKey;
            Current.ContentKeyId = Before.ContentKeyId;
            Current.CurrentRevision = Before.CurrentRevision;
            Current.Size = Before.Size;
            Current.TrashedAt = Before.TrashedAt;
            Current.UpdatedAt = Before.UpdatedAt;

            if (RevisionBefore is not null)
            {
                Current.Revision.Number = RevisionBefore.Number;
                Current.Revision.BaseRevision = RevisionBefore.BaseRevision;
                Current.Revision.StorageKey = RevisionBefore.StorageKey;
                Current.Revision.Device = RevisionBefore.Device;
                Current.Revision.DeviceId = RevisionBefore.DeviceId;
                Current.Revision.Signature = RevisionBefore.Signature;
                Current.Revision.CreatedAt = RevisionBefore.CreatedAt;
            }
        }

        private static Item Copy(Item item) => new()
        {
            ContentKey = item.ContentKey,
            ContentKeyId = item.ContentKeyId,
            CurrentRevision = item.CurrentRevision,
            Size = item.Size,
            TrashedAt = item.TrashedAt,
            UpdatedAt = item.UpdatedAt
        };

        private static Revision Copy(Revision revision) => new()
        {
            Number = revision.Number,
            BaseRevision = revision.BaseRevision,
            StorageKey = revision.StorageKey,
            Device = revision.Device,
            DeviceId = revision.DeviceId,
            Signature = revision.Signature,
            CreatedAt = revision.CreatedAt
        };
    }

    /// <summary>The content went past the item limit while it was read.</summary>
    private sealed class ItemLimitExceededException : IOException;

    /// <summary>A read-only view of the request's content that counts it and stops past the item limit.</summary>
    private sealed class CountingStream(Stream inner, long? limit) : Stream
    {
        public long Count { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => Count;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Counted(inner.Read(buffer, offset, count));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Counted(await inner.ReadAsync(buffer, cancellationToken));

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count,
            CancellationToken cancellationToken) =>
            Counted(await inner.ReadAsync(buffer.AsMemory(offset, count), cancellationToken));

        private int Counted(int read)
        {
            Count += read;

            return limit is { } bound && Count > bound ? throw new ItemLimitExceededException() : read;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
