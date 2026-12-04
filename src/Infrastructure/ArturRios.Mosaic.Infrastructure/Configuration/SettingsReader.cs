namespace ArturRios.Mosaic.Infrastructure.Configuration;

/// <summary>
///     Reads <c>MOSAIC_*</c> settings and collects what is wrong with them, so start-up and
///     <c>--validate-configuration</c> can name every problem at once (Operations &amp; Infrastructure Document,
///     IR-03).
/// </summary>
/// <remarks>
///     A problem names the setting and what it should be, and never contains its value: a value may be a
///     secret, and the problems are printed and logged. A value that is blank, or two double quotes (an env
///     file's empty quoted value with its quotes intact), counts as unset.
/// </remarks>
/// <param name="read">Reads one setting by name, such as <see cref="Environment.GetEnvironmentVariable(string)" />.</param>
public sealed class SettingsReader(Func<string, string?> read)
{
    private const string EmptyQuotedValue = "\"\"";

    private readonly List<string> _problems = [];

    /// <summary>What is wrong with the settings read so far, one line per setting.</summary>
    public IReadOnlyList<string> Problems => _problems;

    /// <summary>Reads the settings from the process environment.</summary>
    public static SettingsReader FromEnvironment() => new(Environment.GetEnvironmentVariable);

    /// <summary>The setting's trimmed value, or <see langword="null" /> when it is unset.</summary>
    public string? Optional(string name)
    {
        var value = read(name)?.Trim();

        return string.IsNullOrEmpty(value) || value == EmptyQuotedValue ? null : value;
    }

    /// <summary>The setting's trimmed value; an unset one is a problem, and the empty string is returned.</summary>
    public string Required(string name)
    {
        var value = Optional(name);

        if (value is null)
        {
            Problem(name, "is not set");
        }

        return value ?? string.Empty;
    }

    /// <summary>A required secret: set, and at least <paramref name="minimumLength" /> characters of printable ASCII.</summary>
    public string RequiredSecret(string name, int minimumLength) =>
        CheckSecret(name, Required(name), minimumLength) ?? string.Empty;

    /// <summary>An optional secret, held to the rules of <see cref="RequiredSecret" /> when it is set.</summary>
    public string? OptionalSecret(string name, int minimumLength) =>
        Optional(name) is { } value ? CheckSecret(name, value, minimumLength) : null;

    /// <summary>A required absolute <c>http</c> or <c>https</c> address.</summary>
    public Uri RequiredHttpUri(string name)
    {
        var value = Required(name);

        if (value.Length == 0)
        {
            return new Uri("http://localhost/");
        }

        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            return uri;
        }

        Problem(name, "is not an absolute http or https address");

        return new Uri("http://localhost/");
    }

    /// <summary>A required UUID.</summary>
    public Guid RequiredGuid(string name)
    {
        var value = Required(name);

        if (Guid.TryParse(value, out var id))
        {
            return id;
        }

        if (value.Length > 0)
        {
            Problem(name, "is not a UUID");
        }

        return Guid.Empty;
    }

    /// <summary>An optional whole number between <paramref name="minimum" /> and <paramref name="maximum" />, or <paramref name="fallback" /> when unset.</summary>
    public long Number(string name, long fallback, long minimum, long maximum)
    {
        var value = Optional(name);

        if (value is null)
        {
            return fallback;
        }

        if (long.TryParse(value, out var number) && number >= minimum && number <= maximum)
        {
            return number;
        }

        Problem(name, $"is not a whole number from {minimum} to {maximum}");

        return fallback;
    }

    /// <summary>An optional <c>true</c> or <c>false</c>, or <paramref name="fallback" /> when unset.</summary>
    public bool Flag(string name, bool fallback)
    {
        var value = Optional(name);

        if (value is null)
        {
            return fallback;
        }

        if (bool.TryParse(value, out var flag))
        {
            return flag;
        }

        Problem(name, "is neither true nor false");

        return fallback;
    }

    /// <summary>Records a problem with <paramref name="name" />, never its value.</summary>
    public void Problem(string name, string what) => _problems.Add($"{name} {what}");

    private string? CheckSecret(string name, string value, int minimumLength)
    {
        if (value.Length == 0)
        {
            return null;
        }

        if (value.Length < minimumLength || value.Any(character => character is < '!' or > '~'))
        {
            Problem(name, $"must be at least {minimumLength} characters of printable ASCII without spaces");

            return null;
        }

        return value;
    }
}
