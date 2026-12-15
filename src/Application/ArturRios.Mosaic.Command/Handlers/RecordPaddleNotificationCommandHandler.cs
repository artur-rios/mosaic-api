using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Data.Relational.Core.Transactions;
using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Command.Payments;
using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Mosaic.Shared.Payments;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     Applies a Paddle notification (UC-75, IR-23): verifies its signature and timestamp before anything else, records it
///     once, applies it to the account's subscription in the same transaction, then announces <c>SubscriptionChanged</c>
///     to the account's devices.
/// </summary>
/// <remarks>
///     <para>
///         <b>Verified first (AF-01).</b> Nothing is read from an unverified body, so a forged notification costs one HMAC
///         and changes nothing (NFR-23).
///     </para>
///     <para>
///         <b>Once (AF-02).</b> A notification already recorded is answered with a success and changes nothing again
///         (NFR-22). The record and the change are saved together: of two deliveries racing, the second fails on the
///         record's unique index and changes nothing either.
///     </para>
///     <para>
///         <b>The account (step 3).</b> The checkout carries the account's public identifier in <c>custom_data</c>
///         (<see cref="PaddleEventReader.AccountKey" />), which Paddle copies to the subscription and its transactions;
///         a refund, which carries none, finds the account through the Paddle subscription the server holds. An account
///         that no longer exists, or a subscription the server does not hold, is recorded and changes nothing (AF-04).
///     </para>
///     <para>
///         <b>The change.</b> <see cref="SubscriptionNotifications" /> holds the rules, the order of events (AF-03) and the
///         refund of the first payment (FR-BL-12) included. Two notifications of one subscription saved at once meet the
///         subscription's concurrency token: the second is not recorded, and Paddle sends it again, to be applied over
///         the first. A subscription the server ended is then cancelled in Paddle, after the change is saved; a failure
///         there leaves it to the daily job, never undoing the end.
///     </para>
///     <para>
///         <b>Logs (NFR-10).</b> Never the body, nor an identifier read from it: what was done, in a fixed vocabulary.
///     </para>
/// </remarks>
public class RecordPaddleNotificationCommandHandler(
    IPaddleSignatureVerifier verifier,
    IAsyncRepository<PaddleNotification, long> notifications,
    IAsyncRepository<Subscription, long> subscriptions,
    IAsyncRepository<Account, long> accounts,
    IAsyncUnitOfWork unitOfWork,
    PaddlePrices prices,
    SubscriptionSettings settings,
    ILiveConnections liveConnections,
    ISubscriptionCanceller canceller,
    TimeProvider clock,
    ILogger<RecordPaddleNotificationCommandHandler> logger)
    : ICommandHandlerAsync<RecordPaddleNotificationCommand, RecordPaddleNotificationCommandOutput>
{
    public async Task<DataOutput<RecordPaddleNotificationCommandOutput?>> HandleAsync(
        RecordPaddleNotificationCommand command, CancellationToken cancellationToken = default)
    {
        var check = verifier.Verify(command.Signature, command.RawBody);

        if (check != PaddleSignatureCheck.Valid)
        {
            logger.LogWarning("Refused a Paddle notification: its signature is {SignatureCheck}", check);
            MosaicMetrics.PaddleNotification("refused");

            return Failure(PaddleNotificationMessages.SignatureRejected);
        }

        if (PaddleEventReader.Read(command.RawBody) is not { } body)
        {
            logger.LogWarning("Refused a signed Paddle notification whose body could not be read");
            MosaicMetrics.PaddleNotification("refused");

            return Failure(PaddleNotificationMessages.Malformed);
        }

        if (await notifications.Query().AnyAsync(x => x.NotificationId == body.NotificationId, cancellationToken))
        {
            return Repeated();
        }

        // Not the request's token from here on: a notification that has begun to be applied is applied or not, never half.
        var now = clock.GetUtcNow();
        var (account, current, refusal) = await LocateAsync(body);
        PaddleEventResult? result = null;

        if (account is not null && body.Event is { } paddleEvent)
        {
            result = SubscriptionNotifications.Apply(account, current, paddleEvent, prices.ById, settings.VaultRetention,
                now);
        }

        var record = new PaddleNotification
        {
            NotificationId = body.NotificationId,
            EventType = body.EventType,
            OccurredAt = body.OccurredAt,
            ProcessedAt = now
        };

        var (saved, repeated) = await SaveAsync(record, account, result);

        if (repeated)
        {
            return Repeated();
        }

        if (!saved)
        {
            MosaicMetrics.PaddleNotification("unavailable");

            return Failure(PaddleNotificationMessages.NotRecorded);
        }

        Log(body.EventType, refusal, result);

        if (result is { MissedRenewal: true })
        {
            logger.LogWarning("The scheduled change missed the renewal and moves to the next one");
            MosaicMetrics.PlanChange("renewal", "missed");
        }

        if (result is { Outcome: PaddleEventOutcome.OtherSubscription, Subscription: { } live })
        {
            WarnDuplicate(PaddleSubscriptionOf(body.Event), live.PaddleSubscriptionId);
        }

        if (account is not null && result is { Subscription: { } subscription })
        {
            await AnnounceAsync(account, subscription, result, now);
        }

        return Success(PaddleNotificationMessages.Recorded);
    }

    /// <summary>
    ///     The account the notification is about and its subscription, or why there is none to change: the account in
    ///     <c>custom_data</c>, else the holder of the Paddle subscription named.
    /// </summary>
    private async Task<(Account?, Subscription?, string?)> LocateAsync(PaddleNotificationBody body)
    {
        var paddleSubscriptionId = PaddleSubscriptionOf(body.Event);

        if (paddleSubscriptionId is null)
        {
            return (null, null, "not-applied");
        }

        var held = await subscriptions.Query()
            .FirstOrDefaultAsync(x => x.PaddleSubscriptionId == paddleSubscriptionId, CancellationToken.None);

        if (body.AccountId is { } publicId)
        {
            var account = await accounts.Query().FirstOrDefaultAsync(x => x.PublicId == publicId, CancellationToken.None);

            if (account is null)
            {
                return (null, null, "unknown-account");
            }

            if (held is not null && held.AccountId != account.Id)
            {
                return (null, null, "account-mismatch");
            }

            var accountId = account.Id;

            return (account, held ?? await subscriptions.Query()
                .FirstOrDefaultAsync(x => x.AccountId == accountId, CancellationToken.None), null);
        }

        if (held is null)
        {
            return (null, null, "unknown-subscription");
        }

        var holderId = held.AccountId;

        return (await accounts.Query().FirstAsync(x => x.Id == holderId, CancellationToken.None), held, null);
    }

    /// <summary>
    ///     Records the notification and saves what it changed, in one transaction. Answers whether it was saved, and
    ///     whether it was not because another delivery recorded it first.
    /// </summary>
    private async Task<(bool Saved, bool Repeated)> SaveAsync(PaddleNotification record, Account? account,
        PaddleEventResult? result)
    {
        IReadOnlyCollection<string> failed = [];
        var recordFailed = false;

        void Check<T>(DataOutput<T> output, bool isRecord = false)
        {
            if (output.Success)
            {
                return;
            }

            failed = [.. output.Errors];
            recordFailed = isRecord;

            throw new NotificationNotSavedException();
        }

        var saved = await unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            Check(await notifications.CreateAsync(record, CancellationToken.None), isRecord: true);

            if (result is { Changed: true, Subscription: { } subscription })
            {
                if (result.IsNew)
                {
                    Check(await subscriptions.CreateAsync(subscription, CancellationToken.None));
                }
                else
                {
                    Check(await subscriptions.UpdateAsync(subscription, CancellationToken.None));
                }
            }

            if (result is { AccountChanged: true } && account is not null)
            {
                Check(await accounts.UpdateAsync(account, CancellationToken.None));
            }
        }, CancellationToken.None);

        if (saved.Success)
        {
            return (true, false);
        }

        // Two deliveries of one notification racing each other: the other one recorded it first.
        if (recordFailed && failed.Contains(RelationalErrors.UniqueViolationMessage))
        {
            return (false, true);
        }

        if (failed.Contains(RelationalErrors.ConcurrencyMessage) || failed.Contains(RelationalErrors.UniqueViolationMessage))
        {
            logger.LogWarning("Did not apply a Paddle notification: another one changed the subscription meanwhile, and "
                              + "Paddle sends it again");
        }
        else
        {
            logger.LogError("Could not record a Paddle notification: {Errors}", failed.Count > 0 ? failed : saved.Errors);
        }

        return (false, false);
    }

    private async Task AnnounceAsync(Account account, Subscription subscription, PaddleEventResult result,
        DateTimeOffset now)
    {
        if (result.Visible)
        {
            await liveConnections.SubscriptionChangedAsync(account.PublicId,
                SubscriptionView.Of(subscription, now, account.StoredBytes, settings.DowngradeWarning),
                CancellationToken.None);
        }

        if (!result.Ended)
        {
            return;
        }

        bool cancelled;

        try
        {
            cancelled = await canceller.CancelAsync(account.PublicId, CancellationToken.None);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            logger.LogWarning("Could not cancel an ended subscription in Paddle ({Failure})", exception.GetType().Name);
            cancelled = false;
        }

        if (!cancelled)
        {
            logger.LogWarning("Paddle has yet to cancel a subscription the server ended; the daily job tries again");
        }
    }

    /// <summary>The Paddle subscription an event is about; null for none.</summary>
    private static string? PaddleSubscriptionOf(PaddleEvent? paddleEvent) => paddleEvent switch
    {
        PaddleSubscriptionEvent e => e.SubscriptionId,
        PaddleTransactionEvent e => e.SubscriptionId,
        PaddleAdjustmentEvent e => e.SubscriptionId,
        _ => null
    };

    /// <summary>
    ///     A second Paddle subscription paid for an account whose subscription is live, as two checkouts paid one after the
    ///     other would make (UC-72): the server keeps the live one and Paddle bills both, so the Owner is told which to
    ///     refund. Only Paddle's two subscription identifiers are logged.
    /// </summary>
    private void WarnDuplicate(string? duplicate, string? live)
    {
        logger.LogWarning("Paddle subscription {Duplicate} was paid for an account whose subscription {Live} is live: it "
                          + "was not applied, and Paddle bills it until it is cancelled and refunded in Paddle",
            duplicate, live);
        MosaicMetrics.PaddleNotification("duplicate-subscription");
    }

    private void Log(string eventType, string? refusal, PaddleEventResult? result)
    {
        var outcome = refusal ?? result?.Outcome switch
        {
            null => "not-applied",
            PaddleEventOutcome.Applied => "applied",
            PaddleEventOutcome.Older => "older",
            PaddleEventOutcome.Ended => "ended",
            PaddleEventOutcome.UnknownPrice => "unknown-price",
            PaddleEventOutcome.UnknownStatus => "unknown-status",
            PaddleEventOutcome.OtherSubscription => "other-subscription",
            PaddleEventOutcome.RefundIgnored => "refund-ignored",
            _ => "unknown-subscription"
        };

        // A price or status the server does not know, or a notification naming two accounts, needs the operator.
        var level = outcome is "unknown-price" or "unknown-status" or "account-mismatch" or "other-subscription"
            ? LogLevel.Warning
            : LogLevel.Information;

        logger.Log(level, "Recorded a Paddle {EventType} notification: {Outcome}", eventType, outcome);
        MosaicMetrics.PaddleNotification(result is { Changed: true } ? "applied" : "recorded");
    }

    private static DataOutput<RecordPaddleNotificationCommandOutput?> Repeated()
    {
        MosaicMetrics.PaddleNotification("repeated");

        return Success(PaddleNotificationMessages.AlreadyRecorded);
    }

    private static DataOutput<RecordPaddleNotificationCommandOutput?> Success(string message) =>
        DataOutput<RecordPaddleNotificationCommandOutput?>.New
            .WithData(new RecordPaddleNotificationCommandOutput())
            .WithMessage(message);

    private static DataOutput<RecordPaddleNotificationCommandOutput?> Failure(string error) =>
        DataOutput<RecordPaddleNotificationCommandOutput?>.New.WithError(error);

    private sealed class NotificationNotSavedException : Exception;
}
