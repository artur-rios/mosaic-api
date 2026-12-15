using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Data.Relational.Core.Transactions;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Command.Validators;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Accounts;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Admin;

/// <summary>What the Owner's grants and removals stand on, and the steps they share (UC-77).</summary>
public sealed record OwnerCommandServices(
    AccountLimits Limits,
    IAsyncRepository<Account, long> Accounts,
    IAsyncRepository<Subscription, long> Subscriptions,
    IAsyncUnitOfWork UnitOfWork,
    OwnerCheck Owner,
    ILiveConnections LiveConnections,
    ITargetRateLimiter Limiter,
    SubscriptionSettings Settings,
    TimeProvider Clock);

/// <summary>
///     The steps the Owner's commands share (UC-77 step 2): payments on, a full device, a well-formed request, the
///     calling account's re-authentication as the Owner (<see cref="OwnerCheck" />) within its budget, and only then the
///     account named by the email; then the command's own change, saved with the account in one transaction and
///     announced to its devices with <c>SubscriptionChanged</c>.
/// </summary>
/// <remarks>
///     The account is looked up only once the caller proved to be the Owner, so nobody else learns whether an email has
///     an account (AF-02). It is found by the email copied from Heimdall at its last sign-in (§4.2), compared ignoring
///     case; two accounts that both keep it, one of them with a stale copy, are refused rather than guessed between.
///     Nothing about the identities is logged (NFR-10).
/// </remarks>
public abstract class OwnerCommandHandler<TCommand, TOutput>(OwnerCommandServices services, ILogger logger)
    where TCommand : OwnerCommand
    where TOutput : OwnerCommandOutput, new()
{
    /// <summary>The rate limiter's scope for the Owner's re-authentications, counted per account (NFR-08).</summary>
    public const string RateLimitScope = "admin-sign-in";

    /// <summary>How many times a change is saved while another writer keeps saving the subscription first.</summary>
    public const int SaveAttempts = 3;

    protected OwnerCommandServices Services { get; } = services;

    protected ILogger Logger { get; } = logger;

    /// <summary>The metric's name for the command: <c>grant</c> or <c>removal</c>.</summary>
    protected abstract string Operation { get; }

    /// <summary>The command's own input problem, checked before Heimdall is asked; <see langword="null" /> when none.</summary>
    protected abstract string? InputProblem(TCommand command, DateTimeOffset now);

    /// <summary>
    ///     The command's change to <paramref name="target" />'s subscription <paramref name="subscription" />, once the
    ///     Owner is proved; it changes the entities, which the caller saves, and answers the output, or a refusal.
    /// </summary>
    protected abstract Task<Change> ChangeAsync(TCommand command, Account target, Subscription? subscription,
        DateTimeOffset now);

    public async Task<DataOutput<TOutput?>> HandleAsync(TCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (!Services.Limits.PaymentsEnabled)
        {
            return Refuse(GrantRefusal.PaymentsDisabled);
        }

        if (command.DeviceKind != DeviceKind.Full)
        {
            MosaicMetrics.AgentDeviceRefused("admin-" + Operation);

            return Refuse(GrantRefusal.AgentDevice);
        }

        var now = Services.Clock.GetUtcNow();

        var problem = EmailProblem(command.Email) ?? InputProblem(command, now) ?? OwnerCheck.Problem(command.Credentials());

        if (problem is not null)
        {
            return Refuse(GrantRefusal.Invalid(problem));
        }

        var caller = await Services.Accounts.Query().AsNoTracking()
            .FirstOrDefaultAsync(x => x.PublicId == command.AccountId, cancellationToken);

        if (caller is null)
        {
            return DataOutput<TOutput?>.New.WithError(AccountMessages.AccountNotFound);
        }

        if (!Services.Limiter.TryAcquire(RateLimitScope, command.AccountId.ToString()))
        {
            Logger.LogWarning("Refused an owner's re-authentication: the account spent its budget");

            return TooManyAttempts(Services.Limiter.Window);
        }

        var check = await Services.Owner.CheckAsync(caller, command.Credentials(), cancellationToken);

        switch (check.Outcome)
        {
            case OwnerCheckOutcome.Challenge:
                return DataOutput<TOutput?>.New
                    .WithData(new TOutput
                    {
                        RequiresTwoFactor = true,
                        ChallengeToken = check.ChallengeToken,
                        TwoFactorMethods = check.Methods
                    })
                    .WithMessage(AdminMessages.OwnerTwoFactorRequired);
            case OwnerCheckOutcome.TooManyAttempts:
                return TooManyAttempts(check.RetryAfter);
            case OwnerCheckOutcome.Refused:
                return Refuse(check.Refusal!);
        }

        return await ApplyAsync(command, cancellationToken);
    }

    private async Task<DataOutput<TOutput?>> ApplyAsync(TCommand command, CancellationToken cancellationToken)
    {
        var email = command.Email!.Trim().ToLowerInvariant();

        for (var attempt = 1; attempt <= SaveAttempts; attempt++)
        {
            // Read afresh each time: a failed save leaves nothing of what it changed in the context.
            var targets = await Services.Accounts.Query()
                .Where(x => x.Email != null && x.Email.ToLower() == email)
                .Take(2)
                .ToListAsync(cancellationToken);

            if (targets.Count != 1)
            {
                Logger.LogWarning("Refused the owner's {Operation}: {Reason}", Operation,
                    targets.Count == 0 ? "no account has the email" : "more than one account has the email");

                return Refuse(targets.Count == 0 ? GrantRefusal.AccountNotFound : GrantRefusal.EmailAmbiguous);
            }

            var target = targets[0];
            var subscription = await Services.Subscriptions.Query()
                .FirstOrDefaultAsync(x => x.AccountId == target.Id, cancellationToken);
            var now = Services.Clock.GetUtcNow();

            var change = await ChangeAsync(command, target, subscription, now);

            if (change.Refusal is { } refusal)
            {
                return Refuse(refusal);
            }

            if (change.Retry)
            {
                continue;
            }

            var failed = await SaveAsync(target, change.Subscription!, change.IsNew);

            if (failed.Count == 0)
            {
                change.Saved?.Invoke();

                var view = SubscriptionView.Of(change.Subscription!, now, target.StoredBytes,
                    Services.Settings.DowngradeWarning);

                await Services.LiveConnections.SubscriptionChangedAsync(target.PublicId, view, CancellationToken.None);

                return DataOutput<TOutput?>.New.WithData(change.Output(view)).WithMessage(change.Message);
            }

            if (!failed.Contains(RelationalErrors.ConcurrencyMessage))
            {
                Logger.LogError("Could not save the owner's {Operation}: {Errors}", Operation, failed);

                return Refuse(GrantRefusal.Unavailable);
            }

            Logger.LogInformation("A subscription changed while the owner's {Operation} was saved; reading it again",
                Operation);
        }

        return Refuse(GrantRefusal.Unavailable);
    }

    /// <summary>Saves the subscription and the account in one transaction; the errors when it failed.</summary>
    private async Task<IReadOnlyCollection<string>> SaveAsync(Account account, Subscription subscription, bool isNew)
    {
        IReadOnlyCollection<string> failed = [];

        void Check<T>(DataOutput<T> output)
        {
            if (output.Success)
            {
                return;
            }

            failed = [.. output.Errors];

            throw new ChangeNotSavedException();
        }

        var saved = await Services.UnitOfWork.ExecuteInTransactionAsync(async () =>
        {
            if (isNew)
            {
                Check(await Services.Subscriptions.CreateAsync(subscription, CancellationToken.None));
            }
            else
            {
                Check(await Services.Subscriptions.UpdateAsync(subscription, CancellationToken.None));
            }

            Check(await Services.Accounts.UpdateAsync(account, CancellationToken.None));
        }, CancellationToken.None);

        return saved.Success ? [] : failed.Count > 0 ? failed : [.. saved.Errors];
    }

    private static string? EmailProblem(string? email) => string.IsNullOrWhiteSpace(email)
        ? AdminMessages.EmailRequired
        : email.Trim().Length > RegisterCommandValidator.MaximumEmailLength
            ? AdminMessages.EmailTooLong
            : null;

    private DataOutput<TOutput?> Refuse(GrantRefusal refusal)
    {
        MosaicMetrics.OwnerCommand(Operation, refusal.Code);

        return DataOutput<TOutput?>.New.WithData(new TOutput { Refusal = refusal }).WithError(refusal.Message);
    }

    private DataOutput<TOutput?> TooManyAttempts(TimeSpan? retryAfter)
    {
        MosaicMetrics.OwnerCommand(Operation, GrantRefusal.TooManyAttempts.Code);

        return RateLimitedOutput.Refuse<TOutput?>(IdentityMessages.TooManyAttempts, retryAfter);
    }

    /// <summary>
    ///     A command's change: its refusal; or that the subscription must be read again; or the subscription to save,
    ///     whether it is new, the message, the output made from the view the devices are told, and what is logged once it
    ///     is saved.
    /// </summary>
    protected sealed record Change(
        GrantRefusal? Refusal = null,
        bool Retry = false,
        Subscription? Subscription = null,
        bool IsNew = false,
        string Message = "",
        Func<SubscriptionView, TOutput>? MakeOutput = null,
        Action? Saved = null)
    {
        public TOutput Output(SubscriptionView view) => MakeOutput!(view);
    }

    /// <summary>Thrown inside the transaction so it rolls back.</summary>
    private sealed class ChangeNotSavedException : Exception;
}
