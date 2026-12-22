using ArturRios.Mosaic.Infrastructure.Configuration;

namespace ArturRios.Mosaic.Infrastructure.CalendarFeeds;

/// <summary>
///     The bounds of each fetch through the calendar pass-through (UC-43 AF-04, FR-CA-11; Operations &amp; Infrastructure
///     Document §3): <c>MOSAIC_CALENDAR_FEED_MAX_BYTES</c>, 10 MiB by default, and
///     <c>MOSAIC_CALENDAR_FEED_TIMEOUT_SECONDS</c>, 20 by default, for the whole fetch, its redirects and its body
///     included (the owner's decision of 2026-12-10). At most <see cref="MaxRedirects" /> redirects are followed.
/// </summary>
/// <remarks>
///     <para>
///         <c>MOSAIC_CALENDAR_FEED_TEST_HOSTS</c> exists for the end-to-end tests alone, whose fake calendar provider has
///         an address on the tests' own private network: it names host names (never ranges) whose addresses the
///         pass-through does not check. It is honoured only when the server runs in the environment named
///         <see cref="TestEnvironment" />; in any other environment, Production included (the default), it is a problem
///         of the configuration and the server refuses to start, so it can neither be switched on by accident nor sit
///         unnoticed. Every other check (the scheme, the redirects, the bounds) still applies to those hosts.
///     </para>
/// </remarks>
public sealed class CalendarFeedOptions
{
    public const string MaxBytesVariable = "MOSAIC_CALENDAR_FEED_MAX_BYTES";
    public const string TimeoutSecondsVariable = "MOSAIC_CALENDAR_FEED_TIMEOUT_SECONDS";
    public const string TestHostsVariable = "MOSAIC_CALENDAR_FEED_TEST_HOSTS";

    /// <summary>The only environment that takes <see cref="TestHostsVariable" />: the end-to-end tests'.</summary>
    public const string TestEnvironment = "E2E";

    /// <summary>10 MiB: the installed apps and the CLI bound their own fetches the same.</summary>
    public const long DefaultMaxBytes = 10 * 1024 * 1024;

    public const long MinimumMaxBytes = 1024;
    public const long MaximumMaxBytes = 100 * 1024 * 1024;
    public const int DefaultTimeoutSeconds = 20;
    public const int MaximumTimeoutSeconds = 120;

    /// <summary>How many redirects a fetch follows (the owner's decision of 2026-12-10).</summary>
    public const int MaxRedirects = 3;

    public static CalendarFeedOptions Default { get; } = new();

    public long MaxBytes { get; init; } = DefaultMaxBytes;

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(DefaultTimeoutSeconds);

    /// <summary>The end-to-end tests' hosts, lowercase; empty in every other environment.</summary>
    public IReadOnlySet<string> TestHosts { get; init; } = new HashSet<string>();

    /// <summary>Whether <paramref name="host" /> is one of <see cref="TestHosts" />, ignoring case and an IPv6 literal's brackets.</summary>
    public bool IsTestHost(string host) => TestHosts.Count > 0 && TestHosts.Contains(Normalize(host));

    /// <summary>Reads the settings of a server running in <paramref name="environment" />.</summary>
    public static CalendarFeedOptions Read(SettingsReader settings, string environment)
    {
        var maxBytes = settings.Number(MaxBytesVariable, DefaultMaxBytes, MinimumMaxBytes, MaximumMaxBytes);
        var timeout = settings.Number(TimeoutSecondsVariable, DefaultTimeoutSeconds, 1, MaximumTimeoutSeconds);

        return new CalendarFeedOptions
        {
            MaxBytes = maxBytes,
            Timeout = TimeSpan.FromSeconds(timeout),
            TestHosts = ReadTestHosts(settings, environment)
        };
    }

    private static HashSet<string> ReadTestHosts(SettingsReader settings, string environment)
    {
        var value = settings.Optional(TestHostsVariable);

        if (value is null)
        {
            return [];
        }

        if (!string.Equals(environment, TestEnvironment, StringComparison.OrdinalIgnoreCase))
        {
            settings.Problem(TestHostsVariable,
                $"is for the end-to-end tests only: it is refused outside the {TestEnvironment} environment");

            return [];
        }

        HashSet<string> hosts = [];

        foreach (var entry in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var host = Normalize(entry);

            if (Uri.CheckHostName(host) == UriHostNameType.Unknown)
            {
                settings.Problem(TestHostsVariable, "holds an entry that is not a host name or an address");

                return [];
            }

            hosts.Add(host);
        }

        return hosts;
    }

    private static string Normalize(string host) => host.Trim().TrimStart('[').TrimEnd(']').ToLowerInvariant();
}
