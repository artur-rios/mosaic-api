namespace ArturRios.Mosaic.Shared.RateLimiting;

/// <summary>
///     The per-target half of the anonymous endpoints' rate limits (Operations &amp; Infrastructure Document,
///     IR-06; NFR-08): requests naming the same target (an email address, an invitation or pairing code) share
///     one budget, whatever address they come from. The per-address half is the
///     <c>anonymous-address</c> rate-limiting policy.
/// </summary>
public interface ITargetRateLimiter
{
    /// <summary>
    ///     Spends one request of the budget of <paramref name="target" /> within <paramref name="scope" />, such
    ///     as <c>("login", email)</c>. Returns <see langword="false" /> when the budget is spent, and the
    ///     endpoint then answers 429.
    /// </summary>
    /// <remarks>Targets are compared ignoring case and surrounding white space, and are kept only in memory.</remarks>
    bool TryAcquire(string scope, string target);

    /// <summary>The length of a target's window: how long a refused caller is asked to wait, at most.</summary>
    TimeSpan Window { get; }

    /// <summary>
    ///     The length of the window of <paramref name="scope" />'s budget: <see cref="Window" />, except for the scopes
    ///     of <see cref="RateLimitScopes" />, which have their own.
    /// </summary>
    TimeSpan WindowOf(string scope);
}
