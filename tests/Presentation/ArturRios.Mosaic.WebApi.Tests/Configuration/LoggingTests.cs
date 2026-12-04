using ArturRios.Mosaic.WebApi.Tests.Support;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Logging;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.WebApi.Tests.Configuration;

public class LoggingTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    [FunctionalFact]
    public async Task GivenATokenInTheHubsQueryString_WhenTheRequestIsLogged_ThenTheTokenIsNowhereInTheLog()
    {
        // Arrange
        var logs = new RecordingLoggerProvider();
        var server = StartServer(options => options.LoggerProviders.Add(logs));
        var token = await IssueTokenAsync(server);

        // Act
        await server.Client.PostAsync($"/hubs/sync/negotiate?negotiateVersion=1&access_token={token}", null, Token);
        await server.Client.GetAsync($"/api/about?access_token={token}", Token);

        // Assert
        Assert.Contains(logs.Entries, entry => entry.Message.StartsWith("Started request with TraceId"));
        Assert.DoesNotContain(logs.Entries, entry => entry.Category.StartsWith("Microsoft.AspNetCore")
                                                     && entry.Level < LogLevel.Warning);
        Assert.All(logs.Entries, entry => Assert.DoesNotContain(token, entry.ToString()));
    }
}
