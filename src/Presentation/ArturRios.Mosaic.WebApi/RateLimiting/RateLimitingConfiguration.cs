using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using ArturRios.Mosaic.Infrastructure.RateLimiting;
using ArturRios.Output;
using Microsoft.AspNetCore.RateLimiting;

namespace ArturRios.Mosaic.WebApi.RateLimiting;

/// <summary>
///     The per-address rate limits of the anonymous endpoints (IR-06, NFR-08): fixed windows per IPv4 address or
///     IPv6 /56, from <see cref="RateLimitOptions" />. A refused request is answered 429 with
///     <c>Retry-After</c> and the API's error envelope.
/// </summary>
/// <remarks>
///     The per-target half is <c>ITargetRateLimiter</c>, which the endpoints that name a target call themselves.
/// </remarks>
public static class RateLimitingConfiguration
{
    /// <summary>The anonymous endpoints' policy: <see cref="RateLimitOptions.Address" /> per address.</summary>
    public const string AnonymousAddressPolicy = "anonymous-address";

    /// <summary>The payment provider's events' policy: <see cref="RateLimitOptions.BillingEvents" /> per address.</summary>
    public const string BillingEventsPolicy = "billing-events";

    /// <summary>
    ///     Session renewals' policy (UC-05): <see cref="RateLimitOptions.Renewal" /> per address, a budget apart from
    ///     <see cref="AnonymousAddressPolicy" />, so the devices behind one address renewing every few minutes never
    ///     spend what their sign-ins need.
    /// </summary>
    public const string SessionRenewalAddressPolicy = "session-renewal-address";

    /// <summary>
    ///     Pairing claims' policy (UC-11): <see cref="RateLimitOptions.Pairing" /> per address, a budget apart from
    ///     <see cref="AnonymousAddressPolicy" />, since a new device asks every few seconds while the User decides.
    /// </summary>
    public const string PairingClaimAddressPolicy = "pairing-claim-address";

    public const string TooManyRequests = "Too many requests; try again later.";

    /// <summary>An IPv6 customer is commonly given a /56, so a single caller is its /56, not one address.</summary>
    private const int IPv6PrefixLength = 56;

    public static IServiceCollection AddMosaicRateLimiting(this IServiceCollection services, RateLimitOptions options)
    {
        services.AddRateLimiter(limiter =>
        {
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            limiter.OnRejected = async (context, cancellationToken) =>
            {
                var retryAfter = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var hint)
                    ? hint
                    : WindowOf(context.HttpContext, options);

                context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                context.HttpContext.Response.Headers.RetryAfter =
                    Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);

                await context.HttpContext.Response.WriteAsJsonAsync(
                    DataOutput<object?>.New.WithError(TooManyRequests), cancellationToken);
            };

            limiter.AddPolicy(AnonymousAddressPolicy, context => PerAddress(context, options.Address));
            limiter.AddPolicy(BillingEventsPolicy, context => PerAddress(context, options.BillingEvents));
            limiter.AddPolicy(SessionRenewalAddressPolicy, context => PerAddress(context, options.Renewal));
            limiter.AddPolicy(PairingClaimAddressPolicy, context => PerAddress(context, options.Pairing));
        });

        return services;
    }

    /// <summary>The partition a caller's address falls in: the IPv4 address, or the IPv6 address's /56.</summary>
    public static string PartitionKey(IPAddress? address)
    {
        if (address is null)
        {
            return "unknown";
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address.ToString();
        }

        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, IPv6PrefixLength / 8, 16 - IPv6PrefixLength / 8);

        return $"{new IPAddress(bytes)}/{IPv6PrefixLength}";
    }

    private static RateLimitPartition<string> PerAddress(HttpContext context, RateLimitBudget budget) =>
        RateLimitPartition.GetFixedWindowLimiter(
            PartitionKey(context.Connection.RemoteIpAddress),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = budget.PermitLimit,
                Window = budget.Window,
                QueueLimit = 0
            });

    private static TimeSpan WindowOf(HttpContext context, RateLimitOptions options) =>
        context.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName switch
        {
            BillingEventsPolicy => options.BillingEvents.Window,
            SessionRenewalAddressPolicy => options.Renewal.Window,
            PairingClaimAddressPolicy => options.Pairing.Window,
            _ => options.Address.Window
        };
}
