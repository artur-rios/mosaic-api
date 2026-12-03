using ArturRios.Mosaic.Shared.Jobs;

namespace ArturRios.Mosaic.Infrastructure.Jobs;

/// <summary>
///     Purges the items that have been in the trash longer than <c>MOSAIC_TRASH_RETENTION_DAYS</c>, with their
///     revisions and stored contents. UC-53 (Purge expired Trash items) gives it its body; until then it does nothing.
/// </summary>
public sealed class TrashPurgeJob : IDailyJob
{
    public string Name => "trash-purge";

    public Task RunAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
