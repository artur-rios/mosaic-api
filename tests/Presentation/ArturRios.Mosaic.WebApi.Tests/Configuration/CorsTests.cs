using System.Net;
using ArturRios.Mosaic.WebApi.Tests.Support;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.WebApi.Tests.Configuration;

public class CorsTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private const string WebOrigin = "https://mosaic.example";

    private static HttpRequestMessage Preflight(string origin)
    {
        var request = new HttpRequestMessage(HttpMethod.Options, "/hubs/sync/negotiate");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "authorization");

        return request;
    }

    [FunctionalFact]
    public async Task GivenTheWebVersionsOrigin_WhenItsBrowserAsksFirst_ThenTheRequestIsAllowedWithCredentials()
    {
        // Arrange
        Env.Set("MOSAIC_CORS_ORIGINS", WebOrigin);
        var server = StartServer();

        // Act
        var response = await server.Client.SendAsync(Preflight(WebOrigin), Token);

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(WebOrigin, response.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Equal("true", response.Headers.GetValues("Access-Control-Allow-Credentials").Single());
    }

    [FunctionalFact]
    public async Task GivenAnotherOrigin_WhenItsBrowserAsksFirst_ThenNothingIsAllowed()
    {
        // Arrange
        Env.Set("MOSAIC_CORS_ORIGINS", WebOrigin);
        var server = StartServer();

        // Act
        var response = await server.Client.SendAsync(Preflight("https://elsewhere.example"), Token);

        // Assert
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }
}
