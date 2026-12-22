using System.Text.Json.Serialization;
using ArturRios.Output;

namespace ArturRios.Mosaic.Shared.RateLimiting;

/// <summary>
///     A refusal for too many attempts (HTTP 429), carrying how long the caller should wait, which the endpoint puts
///     in <c>Retry-After</c> rather than in the body.
/// </summary>
public interface IRateLimitedOutput
{
    TimeSpan RetryAfter { get; }
}

/// <inheritdoc cref="IRateLimitedOutput" />
public sealed class RateLimitedOutput<T> : DataOutput<T>, IRateLimitedOutput
{
    [JsonIgnore]
    public TimeSpan RetryAfter { get; init; }
}

public static class RateLimitedOutput
{
    /// <summary>How long a caller is asked to wait when the one refusing did not say.</summary>
    public static readonly TimeSpan DefaultRetryAfter = TimeSpan.FromMinutes(1);

    /// <summary>A refusal with <paramref name="error" />, asking the caller to wait <paramref name="retryAfter" />.</summary>
    public static DataOutput<T> Refuse<T>(string error, TimeSpan? retryAfter) =>
        new RateLimitedOutput<T> { RetryAfter = retryAfter ?? DefaultRetryAfter }.WithError(error);
}
