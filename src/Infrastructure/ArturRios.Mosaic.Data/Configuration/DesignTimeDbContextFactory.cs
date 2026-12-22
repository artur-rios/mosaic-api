using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ArturRios.Mosaic.Data.Configuration;

/// <summary>
///     Builds an <see cref="AppDbContext" /> for the EF Core command-line tools, which have no access to the
///     application's container. The connection string comes from <c>MOSAIC_DATA_CONNECTIONSTRING</c>.
/// </summary>
public class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public const string ConnectionStringVariable = "MOSAIC_DATA_CONNECTIONSTRING";

    public AppDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable(ConnectionStringVariable);

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"Environment variable '{ConnectionStringVariable}' is unset. Set it before invoking dotnet ef.");
        }

        return Create(connectionString);
    }

    /// <summary>A context on <paramref name="connectionString" />, outside any container: for the tools and <c>--migrate</c>.</summary>
    public static AppDbContext Create(string connectionString) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options);
}
