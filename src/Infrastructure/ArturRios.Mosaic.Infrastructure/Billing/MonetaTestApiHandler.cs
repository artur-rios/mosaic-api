namespace ArturRios.Mosaic.Infrastructure.Billing;

/// <summary>
///     Sends the payment provider's requests to the end-to-end tests' fake Moneta (<c>MOSAIC_MONETA_TEST_API_URL</c>,
///     <see cref="PaymentsOptions.TestApiUrl" />): the scheme, host and port are replaced, the path and query kept.
///     Registered only in the end-to-end tests' environment.
/// </summary>
public sealed class MonetaTestApiHandler(Uri target) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        if (request.RequestUri is { IsAbsoluteUri: true } address)
        {
            request.RequestUri = new UriBuilder(address)
            {
                Scheme = target.Scheme,
                Host = target.Host,
                Port = target.Port
            }.Uri;
        }

        return base.SendAsync(request, cancellationToken);
    }
}
