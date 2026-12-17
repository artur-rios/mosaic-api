using ArturRios.Billing;
using ArturRios.Mosaic.Command.Billing;
using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Command.Tests.Billing;

public class ProviderEventsTests
{
    private static readonly DateTimeOffset s_occurredAt = new(2026, 12, 3, 11, 59, 58, TimeSpan.Zero);

    private static ProviderSubscription Subscription(SubscriptionStates state = SubscriptionStates.Active,
        string? planCode = "syncpro", BillingCycles? cycle = BillingCycles.Yearly, string? reference = null) => new()
        {
            Id = "c4a1d2e3-0000-4000-8000-0000000000b1",
            CustomerId = "c4a1d2e3-0000-4000-8000-0000000000a1",
            State = state,
            RawStatus = state.ToString(),
            PlanCode = planCode,
            Cycle = cycle,
            Quantity = 1,
            PeriodEndsAt = s_occurredAt.AddYears(1),
            CancelsAtPeriodEnd = true,
            Reference = reference
        };

    [UnitFact]
    public void GivenASubscriptionEvent_WhenRead_ThenItCarriesTheSubscriptionInTheDomainsTerms()
    {
        // Act
        var read = ProviderEvents.SubscriptionEventOf(new BillingProviderEvent("evt_1", "subscription.updated",
            s_occurredAt, Subscription(), null));

        // Assert
        Assert.Equal(new ProviderSubscriptionEvent(s_occurredAt, "c4a1d2e3-0000-4000-8000-0000000000b1",
            "c4a1d2e3-0000-4000-8000-0000000000a1", ProviderSubscriptionState.Active,
            new PlanChoice(Plan.SyncPro, BillingPeriod.Yearly), s_occurredAt.AddYears(1), true), read);
    }

    [UnitTheory]
    [InlineData("syncpro", null)]
    [InlineData(null, BillingCycles.Monthly)]
    [InlineData("gold", BillingCycles.Monthly)]
    public void GivenAPlanTheServerDoesNotSell_WhenRead_ThenTheEventHasNoChoice(string? planCode, BillingCycles? cycle)
    {
        // Act
        var read = ProviderEvents.SubscriptionEventOf(new BillingProviderEvent("evt_1", "subscription.updated",
            s_occurredAt, Subscription(planCode: planCode, cycle: cycle), null));

        // Assert
        Assert.Null(read!.Choice);
    }

    [UnitFact]
    public void GivenAnEventOfNoSubscription_WhenRead_ThenThereIsNone()
    {
        // Act
        var read = ProviderEvents.SubscriptionEventOf(new BillingProviderEvent("evt_1", "checkout.paid", s_occurredAt,
            null, null));

        // Assert
        Assert.Null(read);
    }

    [UnitTheory]
    [InlineData(SubscriptionStates.Active, ProviderSubscriptionState.Active)]
    [InlineData(SubscriptionStates.Trialing, ProviderSubscriptionState.Active)]
    [InlineData(SubscriptionStates.PastDue, ProviderSubscriptionState.PastDue)]
    [InlineData(SubscriptionStates.Unpaid, ProviderSubscriptionState.Unpaid)]
    [InlineData(SubscriptionStates.Canceled, ProviderSubscriptionState.Canceled)]
    [InlineData(SubscriptionStates.Incomplete, ProviderSubscriptionState.Other)]
    [InlineData(SubscriptionStates.Paused, ProviderSubscriptionState.Other)]
    [InlineData(SubscriptionStates.Unknown, ProviderSubscriptionState.Other)]
    public void GivenAProviderState_WhenRead_ThenItIsTheStateMosaicTellsApart(SubscriptionStates state,
        ProviderSubscriptionState expected)
    {
        // Act
        var read = ProviderEvents.StateOf(state);

        // Assert
        Assert.Equal(expected, read);
    }

    [UnitFact]
    public void GivenTheReferenceTheCheckoutWasGiven_WhenItsAccountIsRead_ThenItIsThePublicId()
    {
        // Arrange
        var accountId = Guid.NewGuid();

        // Act
        var read = ProviderEvents.AccountOf(Subscription(reference: accountId.ToString("D")));

        // Assert
        Assert.Equal(accountId, read);
    }

    [UnitTheory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("order-42")]
    [InlineData("c4a1d2e300004000800000000000000b")]
    public void GivenNoReferenceOrAnotherAppsReference_WhenItsAccountIsRead_ThenThereIsNone(string? reference)
    {
        // Act
        var read = ProviderEvents.AccountOf(Subscription(reference: reference));

        // Assert
        Assert.Null(read);
    }
}
