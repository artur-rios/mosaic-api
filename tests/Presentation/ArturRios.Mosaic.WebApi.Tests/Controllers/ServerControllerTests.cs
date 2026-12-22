using System.Net;
using System.Text.Json;
using ArturRios.Billing.Moneta.Registration;
using ArturRios.Mosaic.WebApi.Tests.Support;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Functional;
using Microsoft.Extensions.DependencyInjection;

namespace ArturRios.Mosaic.WebApi.Tests.Controllers;

/// <summary>
///     <c>GET /api/server</c> (UC-71): anyone reads whether the server takes payments, and its plans with Moneta's prices,
///     or its limits. Moneta is a fake that counts its calls: the catalogue is read once and kept for an hour.
/// </summary>
public class ServerControllerTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private const string Route = "/api/server";
    private const long MegaByte = 1024L * 1024;
    private const long GigaByte = 1024L * MegaByte;

    private readonly FakeMoneta _moneta = new();

    private WebApiHost<Program> StartWithPayments()
    {
        foreach (var (name, value) in FunctionalFixture.PaymentsOn())
        {
            Env.Set(name, value);
        }

        return StartServer(options => options.ConfigureServices = services =>
            services.AddHttpClient(MonetaBillingRegistration.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => _moneta));
    }

    private static async Task<(HttpResponseMessage Response, string Body, JsonElement Data)> GetAsync(
        WebApiHost<Program> server)
    {
        var response = await server.Client.GetAsync(Route, Token);
        var body = await response.Content.ReadAsStringAsync(Token);

        return (response, body, JsonDocument.Parse(body).RootElement.GetProperty("data"));
    }

    [FunctionalFact]
    public async Task GivenPayments_WhenAnyoneReadsTheServer_ThenItGetsEveryPlanWithItsLimitsAndTheCataloguesPrices()
    {
        // Arrange
        var server = StartWithPayments();

        // Act
        var (response, body, data) = await GetAsync(server);
        await GetAsync(server);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(data.GetProperty("paymentsEnabled").GetBoolean());
        Assert.False(data.TryGetProperty("usdBeforeTax", out _));
        Assert.False(data.TryGetProperty("checkout", out _));
        Assert.Equal(JsonValueKind.Null, data.GetProperty("limits").ValueKind);
        var plans = data.GetProperty("plans").EnumerateArray().ToList();
        Assert.Equal(["Sync", "SyncPlus", "SyncPro"], plans.Select(plan => plan.GetProperty("plan").GetString()));
        Assert.Equal([1 * GigaByte, 10 * GigaByte, 100 * GigaByte],
            plans.Select(plan => plan.GetProperty("storageBytes").GetInt64()));
        Assert.Equal([50 * MegaByte, 200 * MegaByte, 200 * MegaByte],
            plans.Select(plan => plan.GetProperty("itemBytes").GetInt64()));
        var sync = plans[0].GetProperty("prices").EnumerateArray().ToList();
        Assert.Equal(["Monthly", "Yearly"], sync.Select(price => price.GetProperty("period").GetString()));
        var monthly = sync[0].GetProperty("amounts").EnumerateArray().ToList();
        Assert.Equal(["BRL", "USD"], monthly.Select(amount => amount.GetProperty("currency").GetString()));
        Assert.Equal([1490L, 300L], monthly.Select(amount => amount.GetProperty("amount").GetInt64()));
        Assert.Equal([14900L, 3000L],
            sync[1].GetProperty("amounts").EnumerateArray().Select(amount => amount.GetProperty("amount").GetInt64()));
        // Moneta's price identifiers stay in the configuration, and its keys on the server.
        Assert.DoesNotContain("price_functional", body);
        Assert.DoesNotContain(FunctionalFixture.MonetaApiKey, body);
        Assert.DoesNotContain(FunctionalFixture.WebhookSecret, body);
        Assert.Equal([FakeMoneta.Products], _moneta.Calls);
        Assert.Equal($"Bearer {FunctionalFixture.MonetaApiKey}", _moneta.LastAuthorization);
    }

    [FunctionalFact]
    public async Task GivenMonetaUnreachable_WhenAnyoneReadsTheServer_ThenThePlansAreGivenWithoutPrices()
    {
        // Arrange
        _moneta.Unavailable(FakeMoneta.Products);
        var server = StartWithPayments();

        // Act
        var (response, _, data) = await GetAsync(server);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var plans = data.GetProperty("plans").EnumerateArray().ToList();
        Assert.Equal(3, plans.Count);
        Assert.All(plans, plan => Assert.Empty(plan.GetProperty("prices").EnumerateArray()));
    }

    [FunctionalFact]
    public async Task GivenNoPaymentsAndConfiguredLimits_WhenAnyoneReadsTheServer_ThenItHasNoPlansAndGivesItsLimits()
    {
        // Arrange
        Env.Set("MOSAIC_QUOTA_ACCOUNT_BYTES", (5 * GigaByte).ToString());
        Env.Set("MOSAIC_QUOTA_ITEM_BYTES", (2 * MegaByte).ToString());
        var server = StartServer();

        // Act
        var (response, _, data) = await GetAsync(server);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(data.GetProperty("paymentsEnabled").GetBoolean());
        Assert.Empty(data.GetProperty("plans").EnumerateArray());
        Assert.Equal(5 * GigaByte, data.GetProperty("limits").GetProperty("quotaBytes").GetInt64());
        Assert.Equal(2 * MegaByte, data.GetProperty("limits").GetProperty("itemBytes").GetInt64());
    }

    [FunctionalFact]
    public async Task GivenTheDefaultSettings_WhenAnyoneReadsTheServer_ThenPaymentsAreOffAndThereIsNoLimit()
    {
        // Arrange
        Env.Unset("MOSAIC_PAYMENTS_ENABLED");
        var server = StartServer();

        // Act
        var (response, _, data) = await GetAsync(server);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(data.GetProperty("paymentsEnabled").GetBoolean());
        Assert.Empty(data.GetProperty("plans").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("limits").GetProperty("quotaBytes").ValueKind);
        Assert.Equal(JsonValueKind.Null, data.GetProperty("limits").GetProperty("itemBytes").ValueKind);
    }

    [FunctionalFact]
    public async Task GivenTheServer_WhenItIsRead_ThenTheAnswerMayBeCachedBriefly()
    {
        // Arrange
        var server = StartServer();

        // Act
        var (response, _, _) = await GetAsync(server);

        // Assert
        var cacheControl = response.Headers.CacheControl!;
        Assert.True(cacheControl.Public);
        Assert.Equal(TimeSpan.FromMinutes(5), cacheControl.MaxAge);
    }
}
