using System.Net;
using ArturRios.Mosaic.WebApi.Tests.Support;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.WebApi.Tests.Controllers;

public class HealthCheckControllerTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    [FunctionalFact]
    public async Task GivenTheDatabaseAndTheStorageAnswer_WhenTheHealthCheckIsAsked_ThenItAnswersTheContractExactly()
    {
        // Arrange
        var server = StartServer();

        // Act
        var response = await server.Client.GetAsync("/healthcheck", Token);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("""{"status":"Healthy","checks":{"database":"Healthy","storage":"Healthy"}}""",
            await response.Content.ReadAsStringAsync(Token));
    }

    [FunctionalFact]
    public async Task GivenTheStorageVolumeGoneAndHeimdallDown_WhenTheHealthCheckIsAsked_ThenItIsUnhealthyOnTheStorageAlone()
    {
        // Arrange
        var storage = Path.Combine(Fixture.StorageRoot, "..", $"gone-{Guid.NewGuid():N}");
        Env.Set("MOSAIC_STORAGE_PATH", storage);
        Fixture.Heimdall.ReadinessStatus = 500;
        var server = StartServer();
        Directory.Delete(storage);

        try
        {
            // Act
            var response = await server.Client.GetAsync("/healthcheck", Token);

            // Assert
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal("""{"status":"Unhealthy","checks":{"database":"Healthy","storage":"Unhealthy"}}""",
                await response.Content.ReadAsStringAsync(Token));
        }
        finally
        {
            Fixture.Heimdall.ReadinessStatus = 200;
        }
    }
}
