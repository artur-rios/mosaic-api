namespace ArturRios.Mosaic.Shared.Identity;

/// <summary>What a call to Heimdall produced: Heimdall's status and body, or a <see cref="HeimdallFailure" />.</summary>
/// <typeparam name="T">The body's type.</typeparam>
public sealed record HeimdallResult<T>
{
    private HeimdallResult(int statusCode, T? body, HeimdallFailure failure, TimeSpan? retryAfter = null)
    {
        StatusCode = statusCode;
        Body = body;
        Failure = failure;
        RetryAfter = retryAfter;
    }

    /// <summary>Heimdall's HTTP status, or <c>0</c> when there was no usable answer.</summary>
    public int StatusCode { get; }

    /// <summary>Heimdall's answer, read as <typeparamref name="T" />; <see langword="null" /> on a failure or an empty body.</summary>
    public T? Body { get; }

    /// <summary>Why there is no usable answer, or <see cref="HeimdallFailure.None" />.</summary>
    public HeimdallFailure Failure { get; }

    /// <summary>How long Heimdall asked to be left alone (<c>Retry-After</c>), when it said.</summary>
    public TimeSpan? RetryAfter { get; }

    /// <summary>Whether Heimdall answered, successfully or not, within its contract.</summary>
    public bool Answered => Failure == HeimdallFailure.None;

    public static HeimdallResult<T> Answer(int statusCode, T? body, TimeSpan? retryAfter = null) =>
        new(statusCode, body, HeimdallFailure.None, retryAfter);

    public static HeimdallResult<T> Failed(HeimdallFailure failure) =>
        failure == HeimdallFailure.None
            ? throw new ArgumentException("A failed result needs a failure.", nameof(failure))
            : new HeimdallResult<T>(0, default, failure);
}
