using System.Net;
using ArturRios.Mosaic.Infrastructure.Billing;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Infrastructure.Tests.Billing;

public class MonetaTestApiHandlerTests
{
    private sealed class Recording : HttpMessageHandler
    {
        public Uri? Sent { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Sent = request.RequestUri;

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }

    [UnitFact]
    public async Task GivenACallToMoneta_WhenSent_ThenItGoesToTheFakeWithItsPathAndQuery()
    {
        // Arrange
        var recording = new Recording();
        using var client = new HttpClient(new MonetaTestApiHandler(new Uri("http://moneta:8080/")) { InnerHandler = recording });

        // Act
        await client.GetAsync(new Uri("https://moneta.test/api/v1/products?page=2"), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new Uri("http://moneta:8080/api/v1/products?page=2"), recording.Sent);
    }
}
