using ArturRios.Mosaic.Shared.Identity;

namespace ArturRios.Mosaic.Infrastructure.Heimdall;

/// <summary>
///     Heimdall's readiness, for <c>/internal/health</c> only. Not required: while Heimdall is down the server is
///     degraded, and signed-in devices keep syncing.
/// </summary>
public sealed class HeimdallHealthCheck(IHeimdallClient heimdall) : Shared.Health.IServiceHealthCheck
{
    public string Name => "heimdall";

    public bool IsRequired => false;

    public Task<string> CheckAsync(CancellationToken cancellationToken) => heimdall.CheckReadinessAsync(cancellationToken);
}
