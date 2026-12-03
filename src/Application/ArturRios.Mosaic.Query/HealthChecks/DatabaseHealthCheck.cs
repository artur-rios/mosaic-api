using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Shared.Health;
using Microsoft.EntityFrameworkCore;

namespace ArturRios.Mosaic.Query.HealthChecks;

/// <summary>
///     Whether the database answers: a minimal read through the repository abstraction. Required: the server
///     cannot work without it.
/// </summary>
public class DatabaseHealthCheck(IAsyncReadOnlyRepository<PaddleNotification, long> reader) : IServiceHealthCheck
{
    public string Name => "database";

    public bool IsRequired => true;

    public async Task<string> CheckAsync(CancellationToken cancellationToken)
    {
        await reader.Query().AnyAsync(cancellationToken);

        return HealthStatuses.Healthy;
    }
}
