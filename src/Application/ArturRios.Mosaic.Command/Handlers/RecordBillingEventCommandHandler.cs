using ArturRios.Billing;
using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Data.Relational.Core.Transactions;
using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Billing;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     Applies an event of the payment provider's (UC-75, IR-23): the provider's package verifies its signature and
///     timestamp before anything is read; the server records it once, applies it to the account's subscription in the
///     same transaction, then announces <c>SubscriptionChanged</c> to the account's devices.
/// </summary>
/// <remarks>
///     <para>
///         <b>Verified first (AF-01).</b> Nothing is read from an unverified body, so a forged event costs one HMAC and
///         changes nothing (NFR-23).
///     </para>
///     <para>
///         <b>Only subscriptions.</b> The provider sends every event of the seller, other apps' included: an event of no
///         subscription, or of a subscription of no account here, is answered and never recorded.
///     </para>
///     <para>
///         <b>Once (AF-02).</b> An event already recorded is answered with a success and changes nothing again (NFR-22).
///         The record and the change are saved together: of two deliveries racing, the second fails on the record's
///         unique index and changes nothing either.
///     </para>
///     <para>
///         <b>The account (step 3).</b> The checkout carries the account's public identifier as its reference, which the
///         provider hands back with a proof the package verifies (<see cref="ProviderEvents.AccountOf" />); without it, the
///         account is the holder of the provider's subscription named. An event naming an account other than the holder
///         is recorded and changes nothing (AF-04).
///     </para>
///     <para>
///         <b>The change.</b> <see cref="SubscriptionEvents" /> holds the rules and the order of events (AF-03). Two events
///         of one subscription saved at once meet the subscription's concurrency token: the second is not recorded, and the
///         provider sends it again, to be applied over the first.
///     </para>
///     <para>
///         <b>Logs (NFR-10).</b> Never the headers or the body, nor an identifier read from them: what was done, in a
///         fixed vocabulary.
///     </para>
/// </remarks>
public class RecordBillingEventCommandHandler(
    IBillingProvider provider,
    IAsyncRepository<BillingEvent, long> events,
    IAsyncRepository<Subscription, long> subscriptions,
    IAsyncRepository<Account, long> accounts,
    IAsyncUnitOfWork unitOfWork,
    SubscriptionSettings settings,
    ILiveConnections liveConnections,
    TimeProvider clock,
    ILogger<RecordBillingEventCommandHandler> logger)
    : ICommandHandlerAsync<RecordBillingEventCommand, RecordBillingEventCommandOutput>
{
    public async Task<DataOutput<RecordBillingEventCommandOutput?>> HandleAsync(RecordBillingEventCommand command,
        CancellationToken cancellationToken = default)
    {
        var reading = provider.ReadWebhook(command.Headers, command.RawBody, clock.GetUtcNow());

        switch (reading)
        {
            case WebhookReading.Invalid:
                logger.LogWarning("Refused a billing event: its signature or timestamp could not be verified");
                MosaicMetrics.BillingEvent("refused");

                return Failure(BillingEventMessages.SignatureRejected);
            case WebhookReading.Event:
                break;
            default:
                logger.LogWarning("Refused a signed billing event whose body could not be read");
                MosaicMetrics.BillingEvent("refused");

                return Failure(BillingEventMessages.Malformed);
        }

        var billingEvent = ((WebhookReading.Event)reading).BillingEvent;

        if (billingEvent.Subscription is not { } subscription
            || ProviderEvents.SubscriptionEventOf(billingEvent) is not { } subscriptionEvent)
        {
            logger.LogDebug("Ignored a {EventType} billing event: it is no subscription's", billingEvent.EventType);
            MosaicMetrics.BillingEvent("ignored");

            return Success(BillingEventMessages.Ignored);
        }

        if (await events.Query().AnyAsync(x => x.EventId == billingEvent.EventId, cancellationToken))
        {
            return Repeated();
        }

        // Not the request's token from here on: an event that has begun to be applied is applied or not, never half.
        var (account, current, refusal) = await LocateAsync(subscription);

        if (refusal == "unknown-subscription")
        {
            logger.LogDebug("Ignored a billing event of a subscription no account here holds");
            MosaicMetrics.BillingEvent("unknown-subscription");

            return Success(BillingEventMessages.Ignored);
        }

        var now = clock.GetUtcNow();
        var result = account is null
            ? null
            : SubscriptionEvents.Apply(account, current, subscriptionEvent, settings.VaultRetention, now);

        var record = new BillingEvent
        {
            EventId = billingEvent.EventId,
            EventType = billingEvent.EventType,
            OccurredAt = billingEvent.OccurredAt,
            ProcessedAt = now
        };

        var (saved, repeated) = await SaveAsync(record, account, result);

        if (repeated)
        {
            return Repeated();
        }

        if (!saved)
        {
            MosaicMetrics.BillingEvent("unavailable");

            return Failure(BillingEventMessages.NotRecorded);
        }

        Log(billingEvent.EventType, refusal, result);

        if (account is not null && result is { Visible: true, Subscription: { } changed })
        {
            await liveConnections.SubscriptionChangedAsync(account.PublicId,
                SubscriptionView.Of(changed, now, account.StoredBytes, settings.DowngradeWarning),
                CancellationToken.None);
        }

        return Success(BillingEventMessages.Recorded);
    }

    /// <summary>
    ///     The account the subscription is about and its subscription, or why there is none to change: the account its
    ///     verified reference names, else the holder of the provider's subscription.
    /// </summary>
    private async Task<(Account?, Subscription?, string?)> LocateAsync(ProviderSubscription subscription)
    {
        var providerId = subscription.Id;
        var held = await subscriptions.Query()
            .FirstOrDefaultAsync(x => x.ProviderSubscriptionId == providerId, CancellationToken.None);

        if (ProviderEvents.AccountOf(subscription) is { } publicId)
        {
            var account = await accounts.Query().FirstOrDefaultAsync(x => x.PublicId == publicId, CancellationToken.None);

            if (account is null)
            {
                return held is null
                    ? (null, null, "unknown-subscription")
                    : (null, null, "account-mismatch");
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
    ///     Records the event and saves what it changed, in one transaction. Answers whether it was saved, and whether it
    ///     was not because another delivery recorded it first.
    /// </summary>
    private async Task<(bool Saved, bool Repeated)> SaveAsync(BillingEvent record, Account? account,
        SubscriptionEventResult? result)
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

            throw new EventNotSavedException();
        }

        var saved = await unitOfWork.ExecuteInTransactionAsync(async () =>
        {
            Check(await events.CreateAsync(record, CancellationToken.None), isRecord: true);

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

        // Two deliveries of one event racing each other: the other one recorded it first.
        if (recordFailed && failed.Contains(RelationalErrors.UniqueViolationMessage))
        {
            return (false, true);
        }

        if (failed.Contains(RelationalErrors.ConcurrencyMessage) || failed.Contains(RelationalErrors.UniqueViolationMessage))
        {
            logger.LogWarning("Did not apply a billing event: another one changed the subscription meanwhile, and the "
                              + "provider sends it again");
        }
        else
        {
            logger.LogError("Could not record a billing event: {Errors}", failed.Count > 0 ? failed : saved.Errors);
        }

        return (false, false);
    }

    private void Log(string eventType, string? refusal, SubscriptionEventResult? result)
    {
        var outcome = refusal ?? result?.Outcome switch
        {
            SubscriptionEventOutcome.Applied => "applied",
            SubscriptionEventOutcome.Older => "older",
            SubscriptionEventOutcome.Ended => "ended",
            SubscriptionEventOutcome.UnknownPrice => "unknown-price",
            SubscriptionEventOutcome.UnknownStatus => "unknown-status",
            SubscriptionEventOutcome.OtherSubscription => "other-subscription",
            _ => "not-applied"
        };

        // A price or status the server does not know, or an event naming two accounts, needs the operator.
        var level = outcome is "unknown-price" or "unknown-status" or "account-mismatch" or "other-subscription"
            ? LogLevel.Warning
            : LogLevel.Information;

        logger.Log(level, "Recorded a {EventType} billing event: {Outcome}", eventType, outcome);

        if (outcome == "other-subscription")
        {
            // A second subscription paid for an account whose own is live, as two checkouts paid one after the other
            // make (UC-72): the server keeps the live one, and the provider bills both until one is cancelled there.
            logger.LogWarning("A second subscription was paid for an account whose subscription is live: it was not "
                              + "applied, and the provider bills it until it is cancelled and refunded there");
            MosaicMetrics.BillingEvent("duplicate-subscription");
        }

        MosaicMetrics.BillingEvent(refusal is "account-mismatch"
            ? "account-mismatch"
            : result is { Changed: true } ? "applied" : "recorded");
    }

    private static DataOutput<RecordBillingEventCommandOutput?> Repeated()
    {
        MosaicMetrics.BillingEvent("repeated");

        return Success(BillingEventMessages.AlreadyRecorded);
    }

    private static DataOutput<RecordBillingEventCommandOutput?> Success(string message) =>
        DataOutput<RecordBillingEventCommandOutput?>.New
            .WithData(new RecordBillingEventCommandOutput())
            .WithMessage(message);

    private static DataOutput<RecordBillingEventCommandOutput?> Failure(string error) =>
        DataOutput<RecordBillingEventCommandOutput?>.New.WithError(error);

    private sealed class EventNotSavedException : Exception;
}
