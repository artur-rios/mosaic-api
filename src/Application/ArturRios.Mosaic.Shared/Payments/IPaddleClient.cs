using ArturRios.Mosaic.Shared.Health;

namespace ArturRios.Mosaic.Shared.Payments;

/// <summary>
///     The one way the server reaches Paddle Billing's API (Operations &amp; Infrastructure Document, IR-23):
///     the sandbox or the live API by <c>MOSAIC_PADDLE_ENVIRONMENT</c>, authenticated with the API key, never
///     logging a body. The billing use cases (UC-72 onwards) add their calls to it.
/// </summary>
public interface IPaddleClient
{
    /// <summary>
    ///     Whether Paddle's API answers the server's key: <see cref="HealthStatuses.Healthy" /> or
    ///     <see cref="HealthStatuses.Unhealthy" />.
    /// </summary>
    Task<string> CheckAvailabilityAsync(CancellationToken cancellationToken);

    /// <summary>
    ///     Cancels the Paddle subscription <paramref name="subscriptionId" /> at once, so Paddle bills it no more (UC-08
    ///     step 4, FR-BL-12). Answers whether it is cancelled: <see langword="true" /> when Paddle cancelled it now, had
    ///     cancelled it already, or does not know it; <see langword="false" /> when it could not be told now. Never throws
    ///     for Paddle's answer or its absence.
    /// </summary>
    Task<bool> CancelSubscriptionAsync(string subscriptionId, CancellationToken cancellationToken);

    /// <summary>
    ///     Creates the transaction a checkout pays (UC-72 step 2, FR-BL-03): one of <paramref name="priceId" />, with the
    ///     custom data naming the account by its public identifier <paramref name="accountId" />, and nothing else of it.
    ///     Answers the transaction and its checkout's address, or <see langword="null" /> when Paddle could not be reached,
    ///     refused, or answered no usable checkout address. Never throws for Paddle's answer or its absence.
    /// </summary>
    Task<PaddleCheckout?> CreateCheckoutAsync(string priceId, Guid accountId, CancellationToken cancellationToken);

    /// <summary>
    ///     Changes the price of the Paddle subscription <paramref name="change" /> names (UC-73), billed as it says. Answers
    ///     what Paddle did; never throws for Paddle's answer or its absence.
    /// </summary>
    Task<PaddleUpdate> ChangeItemsAsync(PaddleItemsChange change, CancellationToken cancellationToken);

    /// <summary>
    ///     Previews the change <paramref name="change" /> describes without making it (UC-73 step 1): what Paddle would
    ///     charge now and from the renewal. Never throws for Paddle's answer or its absence.
    /// </summary>
    Task<PaddleUpdatePreview> PreviewItemsChangeAsync(PaddleItemsChange change, CancellationToken cancellationToken);

    /// <summary>
    ///     Creates a session of Paddle's customer portal for the customer <paramref name="customerId" /> and its
    ///     subscription <paramref name="subscriptionId" /> (UC-74 step 1), sending Paddle nothing but these identifiers.
    ///     Answers its links, or <see langword="null" /> when Paddle could not be reached, refused, or answered no usable
    ///     overview link. Never throws for Paddle's answer or its absence, and never logs a link.
    /// </summary>
    Task<PaddlePortalSession?> CreatePortalSessionAsync(string customerId, string subscriptionId,
        CancellationToken cancellationToken);
}
