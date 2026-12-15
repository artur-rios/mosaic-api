using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Admin;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Metrics;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     The Owner removes an account's grant (UC-77 step 4, FR-BL-11): once the caller proved to be the Owner
///     (<see cref="OwnerCheck" />), the grant ends now, the one way any subscription ends (UC-76): uploads stop, and the
///     server keeps the vault for <c>MOSAIC_SUBSCRIPTION_VAULT_RETENTION_DAYS</c> before deleting it. The account's devices
///     are told <c>SubscriptionChanged</c>.
/// </summary>
/// <remarks>
///     An account without a grant that still accepts uploads, none, a paid subscription, or a grant already over, is
///     refused with <c>no-grant</c>, and nothing changes. The log never says whose grant it was (NFR-10).
/// </remarks>
public class RemoveGrantCommandHandler(OwnerCommandServices services, ILogger<RemoveGrantCommandHandler> logger)
    : OwnerCommandHandler<RemoveGrantCommand, RemoveGrantCommandOutput>(services, logger),
        ICommandHandlerAsync<RemoveGrantCommand, RemoveGrantCommandOutput>
{
    protected override string Operation => "removal";

    protected override string? InputProblem(RemoveGrantCommand command, DateTimeOffset now) => null;

    protected override Task<Change> ChangeAsync(RemoveGrantCommand command, Account target, Subscription? subscription,
        DateTimeOffset now)
    {
        if (SubscriptionGrants.Remove(target, subscription, now, Services.Settings.VaultRetention)
            != GrantRemovalOutcome.Removed)
        {
            Logger.LogWarning("Refused the owner's removal: the account has no grant");

            return Task.FromResult(new Change(GrantRefusal.NoGrant));
        }

        return Task.FromResult(new Change(Subscription: subscription, Message: AdminMessages.GrantRemoved,
            MakeOutput: view => new RemoveGrantCommandOutput { Subscription = view, VaultDeletesAt = target.VaultDeletesAt },
            Saved: () =>
            {
                MosaicMetrics.OwnerCommand(Operation, "removed");
                Logger.LogInformation("The owner removed an account's grant: it ended");
            }));
    }
}
