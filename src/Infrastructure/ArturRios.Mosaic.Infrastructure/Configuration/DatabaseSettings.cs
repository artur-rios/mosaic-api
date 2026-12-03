namespace ArturRios.Mosaic.Infrastructure.Configuration;

/// <summary>
///     The database settings (Operations &amp; Infrastructure Document §3): <c>MOSAIC_DATA_CONNECTIONSTRING</c>
///     and <c>MOSAIC_DATA_DATABASETYPE</c>, which must be <c>PostgreSql</c>. The two
///     <c>AddDataConfigFromEnvironment</c> reads, checked here first so a missing one is named with the rest
///     rather than thrown alone.
/// </summary>
public sealed class DatabaseSettings
{
    public const string Prefix = "MOSAIC_DATA";
    public const string ConnectionStringVariable = Prefix + "_CONNECTIONSTRING";
    public const string DatabaseTypeVariable = Prefix + "_DATABASETYPE";
    public const string PostgreSql = "PostgreSql";

    /// <summary>The connection string. Secret: it carries the password, and is never logged.</summary>
    public string ConnectionString { get; init; } = string.Empty;

    public static DatabaseSettings Read(SettingsReader settings)
    {
        var connectionString = settings.Required(ConnectionStringVariable);
        var type = settings.Required(DatabaseTypeVariable);

        if (type.Length > 0 && !string.Equals(type, PostgreSql, StringComparison.OrdinalIgnoreCase))
        {
            settings.Problem(DatabaseTypeVariable, $"must be {PostgreSql}");
        }

        return new DatabaseSettings { ConnectionString = connectionString };
    }
}
