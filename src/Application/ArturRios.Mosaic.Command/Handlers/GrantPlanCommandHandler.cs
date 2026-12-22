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
///         A grant replaces the plan and end of a grant, and takes the place of a paid subscription that ended
///         (<see cref="SubscriptionGrants" />). One the payment provider may still bill, active, past due, cancelled until
///         the provider ends it, or suspended for a payment overdue, is refused until the provider ends it (AF-03).
///     </para>
///     <para>The log says what was granted and what it replaced, never to whom (NFR-10).</para>
/// </remarks>
public class GrantPlanCommandHandler(
    OwnerCommandServices services,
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

    protected override Task<Change> ChangeAsync(GrantPlanCommand command, Account target,
        Subscription? subscription, DateTimeOffset now)
    {
        var plan = PlanNamed(command.Plan)!.Value;
        var result = SubscriptionGrants.Grant(target, subscription, plan, command.EndsAt, now);

        if (result.Outcome == GrantOutcome.PaidSubscriptionLive)
        {
            Logger.LogWarning("Refused the owner's grant: the account's paid subscription is live");

            return Task.FromResult(new Change(GrantRefusal.PaidSubscriptionLive));
        }

        return Task.FromResult(new Change(Subscription: result.Subscription, IsNew: result.IsNew, Message: AdminMessages.Granted,
            MakeOutput: view => new GrantPlanCommandOutput { Subscription = view, Replaced = result.Replaced.ToString() },
            Saved: () =>
            {
                MosaicMetrics.OwnerCommand(Operation, "granted");
                Logger.LogInformation("The owner granted {Plan} to an account {Until}, replacing {Replaced}", plan,
                    command.EndsAt is null ? "with no end" : "until a date", Replacing(result.Replaced));
            }));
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
