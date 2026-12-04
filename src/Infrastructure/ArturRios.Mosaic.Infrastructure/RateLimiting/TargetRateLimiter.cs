using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using ArturRios.Mosaic.Shared.RateLimiting;

namespace ArturRios.Mosaic.Infrastructure.RateLimiting;

/// <summary>
///     <see cref="ITargetRateLimiter" /> as a fixed window per target, in memory, on the server's clock.
/// </summary>
/// <remarks>
///     <para>
///         Targets are kept as SHA-256 digests of their normalized form, so the memory of a running server
///         holds no list of the email addresses or codes recently tried.
///     </para>
///     <para>
///         Windows that have ended are swept away once the table grows past <see cref="SweepThreshold" />
///         entries, so a flood of distinct targets cannot grow it without bound. The budget restarts with
///         the process, which is acceptable for a limit meant to slow guessing, not to account for it.
///     </para>
/// </remarks>
public sealed class TargetRateLimiter(RateLimitOptions options, TimeProvider clock) : ITargetRateLimiter
{
    /// <summary>How many targets are held before the ended windows are swept.</summary>
    public const int SweepThreshold = 10_000;

    private readonly ConcurrentDictionary<string, OpenWindow> _windows = new(StringComparer.Ordinal);

    public TimeSpan Window => options.Target.Window;

    /// <summary>How many targets are being tracked, for tests.</summary>
    public int TrackedTargets => _windows.Count;

    public bool TryAcquire(string scope, string target)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        ArgumentNullException.ThrowIfNull(target);

        var now = clock.GetUtcNow();
        var budget = options.Target;

        if (_windows.Count >= SweepThreshold)
        {
            Sweep(now, budget.Window);
        }

        var window = _windows.GetOrAdd(KeyOf(scope, target), _ => new OpenWindow(now));

        lock (window)
        {
            if (now - window.StartedAt >= budget.Window)
            {
                window.StartedAt = now;
                window.Count = 0;
            }

            if (window.Count >= budget.PermitLimit)
            {
                return false;
            }

            window.Count++;

            return true;
        }
    }

    private void Sweep(DateTimeOffset now, TimeSpan length)
    {
        foreach (var (key, window) in _windows)
        {
            if (now - window.StartedAt >= length)
            {
                _windows.TryRemove(key, out _);
            }
        }
    }

    private static string KeyOf(string scope, string target)
    {
        var normalized = $"{scope}\n{target.Trim().ToUpperInvariant()}";

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

    private sealed class OpenWindow(DateTimeOffset startedAt)
    {
        public DateTimeOffset StartedAt { get; set; } = startedAt;

        public int Count { get; set; }
    }
}
