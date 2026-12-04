namespace ArturRios.Mosaic.Infrastructure.Configuration;

/// <summary>
///     The server's settings are missing or wrong: it refuses to start (IR-03). The message names every
///     setting at fault and what it should be, never a value.
/// </summary>
public sealed class InvalidConfigurationException(IReadOnlyList<string> problems)
    : Exception("The configuration is invalid: " + string.Join("; ", problems))
{
    public IReadOnlyList<string> Problems { get; } = problems;
}
