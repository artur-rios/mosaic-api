using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Admin;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Metrics;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     The Owner grants an account a plan for free, until a date or with no end (UC-77 steps 1–3, FR-BL-11, BR-66): once
///     the caller proved to be the Owner (<see cref="OwnerCheck" />), the account named by the email has the plan as an
///     active subscription that accepts uploads, its vault's deletion date cleared, and its devices are told
///     <c>SubscriptionChanged</c>, so they start syncing.
/// </summary>
/// <remarks>
///     <para>
///         A grant replaces the plan and end of a grant, and takes the place of a paid subscription that no longer
///         accepts uploads (<see cref="SubscriptionGrants" />). One that still does, active, past due or cancelled within
///         the period paid, is refused until it is cancelled and its period ends (AF-03). An ended paid subscription that
///         Paddle has yet to confirm it stopped billing is cancelled in Paddle first, as closing an account does; when
///         Paddle cannot be reached, nothing is granted.
///     </para>
///     <para>The log says what was granted and what it replaced, never to whom (NFR-10).</para>
/// </remarks>
public class GrantPlanCommandHandler(
    OwnerCommandServices services,
    ISubscriptionCanceller canceller,
    ILogger<GrantPlanCommandHandler> logger)
    : OwnerCommandHandler<GrantPlanCommand, GrantPlanCommandOutput>(services, logger),
        ICommandHandlerAsync<GrantPlanCommand, GrantPlanCommandOutput>
{
    protected override string Operation => "grant";

    protected override string? InputProblem(GrantPlanCommand command, DateTimeOffset now)
    {
        if (PlanNamed(command.Plan) is null)
        {
            return AdminMessages.PlanInvalid;
        }

        return command.EndsAt is { } end && end <= now ? AdminMessages.GrantEndPast : null;
    }

    protected override async Task<Change> ChangeAsync(GrantPlanCommand command, Account target,
        Subscription? subscription, DateTimeOffset now)
    {
        var plan = PlanNamed(command.Plan)!.Value;
        var result = SubscriptionGrants.Grant(target, subscription, plan, command.EndsAt, now);

        switch (result.Outcome)
        {
            case GrantOutcome.PaidSubscriptionLive:
                Logger.LogWarning("Refused the owner's grant: the account's paid subscription is live");

                return new Change(GrantRefusal.PaidSubscriptionLive);
            case GrantOutcome.PaddleCancelPending:
                return await CancelInPaddleAsync(target);
        }

        return new Change(Subscription: result.Subscription, IsNew: result.IsNew, Message: AdminMessages.Granted,
            MakeOutput: view => new GrantPlanCommandOutput { Subscription = view, Replaced = result.Replaced.ToString() },
            Saved: () =>
            {
                MosaicMetrics.OwnerCommand(Operation, "granted");
                Logger.LogInformation("The owner granted {Plan} to an account {Until}, replacing {Replaced}", plan,
                    command.EndsAt is null ? "with no end" : "until a date", Replacing(result.Replaced));
            });
    }

    /// <summary>
    ///     Asks Paddle to stop billing the account's ended subscription, so a grant does not drop the daily retry (UC-75):
    ///     once it has, the subscription is read again; when it cannot, nothing is granted.
    /// </summary>
    private async Task<Change> CancelInPaddleAsync(Account target)
    {
        bool cancelled;

        try
        {
            cancelled = await canceller.CancelAsync(target.PublicId, CancellationToken.None);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Logger.LogWarning("Could not ask Paddle to cancel an ended subscription before a grant ({Failure})",
                exception.GetType().Name);
            cancelled = false;
        }

        if (!cancelled)
        {
            Logger.LogWarning("Refused the owner's grant: Paddle has yet to stop billing the account's ended subscription");

            return new Change(GrantRefusal.PaddleUnavailable);
        }

        return new Change(Retry: true);
    }

    private static string Replacing(GrantReplacement replaced) => replaced switch
    {
        GrantReplacement.Grant => "a grant",
        GrantReplacement.Subscription => "a paid subscription that ended",
        _ => "nothing"
    };

    /// <summary>The plan <paramref name="name" /> names, as <c>GET /api/server</c> names them; none for another name.</summary>
    public static Plan? PlanNamed(string? name) =>
        Enum.GetValues<Plan>().Select(value => (Plan?)value).FirstOrDefault(value => value.ToString() == name);
}
