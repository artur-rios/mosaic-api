using System.Net;
using System.Text.Json;
using ArturRios.Mosaic.Infrastructure.Registration;
using ArturRios.Mosaic.WebApi.Tests.Support;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Functional;
using Microsoft.Extensions.DependencyInjection;

namespace ArturRios.Mosaic.WebApi.Tests.Controllers;

/// <summary>
///     <c>GET /api/server</c> (UC-71): anyone reads whether the server takes payments, and its plans or its limits. Paddle
///     is a stub that counts its requests: reading the plans never calls it.
/// </summary>
public class ServerControllerTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private const string Route = "/api/server";
    private const long MegaByte = 1024L * 1024;
    private const long GigaByte = 1024L * MegaByte;

    private readonly StubHandler _paddleApi = new(HttpStatusCode.OK);

    private WebApiHost<Program> StartWithPayments()
    {
        foreach (var (name, value) in FunctionalFixture.PaymentsOn())
        {
            Env.Set(name, value);
        }

        return StartServer(options => options.ConfigureServices = services =>
            services.AddHttpClient(InfrastructureServiceCollectionExtensions.PaddleClientName)
                .ConfigurePrimaryHttpMessageHandler(() => _paddleApi));
    }

    private static async Task<(HttpResponseMessage Response, string Body, JsonElement Data)> GetAsync(
        WebApiHost<Program> server)
    {
        var response = await server.Client.GetAsync(Route, Token);
        var body = await response.Content.ReadAsStringAsync(Token);

        return (response, body, JsonDocument.Parse(body).RootElement.GetProperty("data"));
    }

    [FunctionalFact]
    public async Task GivenPayments_WhenAnyoneReadsTheServer_ThenItGetsEveryPlanWithItsLimitsAndPricesWithoutPaddleBeingCalled()
    {
        // Arrange
        var server = StartWithPayments();

        // Act
        var (response, body, data) = await GetAsync(server);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(data.GetProperty("paymentsEnabled").GetBoolean());
        Assert.True(data.GetProperty("usdBeforeTax").GetBoolean());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("limits").ValueKind);
        var plans = data.GetProperty("plans").EnumerateArray().ToList();
        Assert.Equal(["Sync", "SyncPlus", "SyncPro"], plans.Select(plan => plan.GetProperty("plan").GetString()));
        Assert.Equal([1 * GigaByte, 10 * GigaByte, 100 * GigaByte],
            plans.Select(plan => plan.GetProperty("storageBytes").GetInt64()));
        Assert.Equal([50 * MegaByte, 200 * MegaByte, 200 * MegaByte],
            plans.Select(plan => plan.GetProperty("itemBytes").GetInt64()));
        var sync = plans[0].GetProperty("prices").EnumerateArray().ToList();
        Assert.Equal(["Monthly", "Yearly"], sync.Select(price => price.GetProperty("period").GetString()));
        Assert.Equal([400L, 4000L], sync.Select(price => price.GetProperty("usdCents").GetInt64()));
        Assert.Equal([1990L, 19900L], sync.Select(price => price.GetProperty("brlCents").GetInt64()));
        // Paddle's price identifiers stay in the configuration; the checkout page's public values are answered (UC-72).
        Assert.DoesNotContain("pri_functional", body);
        Assert.DoesNotContain(FunctionalFixture.PaddleApiKey, body);
        Assert.DoesNotContain(FunctionalFixture.NotificationSecret, body);
        var checkout = data.GetProperty("checkout");
        Assert.Equal("sandbox", checkout.GetProperty("environment").GetString());
        Assert.Equal("test_functional_tests_client_token", checkout.GetProperty("clientToken").GetString());
        Assert.Equal(0, _paddleApi.Requests);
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
        Assert.Equal(JsonValueKind.Null, data.GetProperty("checkout").ValueKind);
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
