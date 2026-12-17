using ArturRios.Billing;
using ArturRios.Mosaic.Domain.Billing;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Infrastructure.Billing;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Util.Test.Attributes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace ArturRios.Mosaic.Infrastructure.Tests.Billing;

public sealed class CachedPlanPricesTests : IDisposable
{
    private readonly Mock<IBillingProvider> _provider = new();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));
    private readonly CachedPlanPrices _prices;

    public CachedPlanPricesTests() =>
        _prices = new CachedPlanPrices(_provider.Object, _clock, NullLogger<CachedPlanPrices>.Instance);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _prices.Dispose();

    private void ProviderAnswers(params Price[] prices) =>
        _provider.Setup(provider => provider.GetPricesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(BillingResult<IReadOnlyList<Price>>.Ok(prices));

    private void ProviderIsUnavailable() =>
        _provider.Setup(provider => provider.GetPricesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(BillingResult<IReadOnlyList<Price>>.Unavailable());

    private static Price Price(string code, BillingCycles? cycle, params PriceAmount[] amounts) =>
        new(code, cycle, amounts);

    private void Asked(int times) =>
        _provider.Verify(provider => provider.GetPricesAsync(It.IsAny<CancellationToken>()), Times.Exactly(times));

    [UnitFact]
    public async Task GivenTheCatalogue_WhenThePricesAreRead_ThenThePlansSoldAreGivenWithTheirAmountsByCurrency()
    {
        // Arrange
        ProviderAnswers(
            Price("syncplus", BillingCycles.Monthly, new PriceAmount(800, "USD"), new PriceAmount(3990, "BRL")),
            Price("syncplus", BillingCycles.Yearly, new PriceAmount(8000, "USD")),
            Price("stickers", null, new PriceAmount(500, "USD")),
            Price("gold", BillingCycles.Monthly, new PriceAmount(9900, "USD")));

        // Act
        var prices = await _prices.GetAsync(Token);

        // Assert
        Assert.Equal(2, prices.Count);
        var monthly = Assert.Single(prices, price => price.Choice == new PlanChoice(Plan.SyncPlus, BillingPeriod.Monthly));
        Assert.Equal([new PriceAmountView("BRL", 3990), new PriceAmountView("USD", 800)], monthly.Amounts);
        Assert.Contains(prices, price => price.Choice == new PlanChoice(Plan.SyncPlus, BillingPeriod.Yearly));
    }

    [UnitFact]
    public async Task GivenPricesReadWithinTheHour_WhenReadAgain_ThenTheProviderIsNotAskedAgain()
    {
        // Arrange
        ProviderAnswers(Price("sync", BillingCycles.Monthly, new PriceAmount(300, "USD")));
        await _prices.GetAsync(Token);
        _clock.Advance(CachedPlanPrices.Lifetime - TimeSpan.FromSeconds(1));

        // Act
        var prices = await _prices.GetAsync(Token);

        // Assert
        Assert.Single(prices);
        Asked(1);
    }

    [UnitFact]
    public async Task GivenPricesReadOverAnHourAgo_WhenRead_ThenTheProviderIsAskedAgain()
    {
        // Arrange
        ProviderAnswers(Price("sync", BillingCycles.Monthly, new PriceAmount(300, "USD")));
        await _prices.GetAsync(Token);
        _clock.Advance(CachedPlanPrices.Lifetime);
        ProviderAnswers(Price("sync", BillingCycles.Monthly, new PriceAmount(350, "USD")));

        // Act
        var prices = await _prices.GetAsync(Token);

        // Assert
        Assert.Equal(350, Assert.Single(Assert.Single(prices).Amounts).Amount);
        Asked(2);
    }

    [UnitFact]
    public async Task GivenTheProviderUnavailable_WhenRead_ThenTheLastPricesAreServedAndItIsAskedAgainAMinuteLater()
    {
        // Arrange
        ProviderAnswers(Price("sync", BillingCycles.Monthly, new PriceAmount(300, "USD")));
        await _prices.GetAsync(Token);
        _clock.Advance(CachedPlanPrices.Lifetime);
        ProviderIsUnavailable();

        // Act
        var served = await _prices.GetAsync(Token);
        var again = await _prices.GetAsync(Token);
        _clock.Advance(CachedPlanPrices.RetryAfter);
        await _prices.GetAsync(Token);

        // Assert
        Assert.Single(served);
        Assert.Single(again);
        Asked(3);
    }

    [UnitFact]
    public async Task GivenTheProviderNeverAnswered_WhenRead_ThenThereAreNoPrices()
    {
        // Arrange
        ProviderIsUnavailable();

        // Act
        var prices = await _prices.GetAsync(Token);

        // Assert
        Assert.Empty(prices);
    }

    [UnitFact]
    public async Task GivenNoPayments_WhenThePricesAreRead_ThenThereAreNone()
    {
        // Act
        var prices = await new NoPlanPrices().GetAsync(Token);

        // Assert
        Assert.Empty(prices);
    }
}
