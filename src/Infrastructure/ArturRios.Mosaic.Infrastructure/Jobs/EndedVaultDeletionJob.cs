using ArturRios.Mosaic.Shared.Jobs;

namespace ArturRios.Mosaic.Infrastructure.Jobs;

/// <summary>
///     Deletes the vaults of the accounts whose subscription ended more than
///     <c>MOSAIC_SUBSCRIPTION_VAULT_RETENTION_DAYS</c> (30) days ago, with their stored contents. UC-76 (End a
///     subscription) gives it its body; until then it does nothing.
/// </summary>
public sealed class EndedVaultDeletionJob : IDailyJob
{
    public string Name => "ended-vault-deletion";

    public Task RunAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
