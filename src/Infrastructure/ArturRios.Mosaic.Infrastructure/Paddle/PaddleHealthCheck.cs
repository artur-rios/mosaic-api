using ArturRios.Mosaic.Shared.Health;
using ArturRios.Mosaic.Shared.Payments;

namespace ArturRios.Mosaic.Infrastructure.Paddle;

/// <summary>
///     Whether Paddle's API answers, for <c>/internal/health</c> only and only with payments on. Not required:
///     while Paddle is down the server is degraded, and syncing goes on.
/// </summary>
public sealed class PaddleHealthCheck(IPaddleClient paddle) : IServiceHealthCheck
{
    public string Name => "paddle";

    public bool IsRequired => false;

    public Task<string> CheckAsync(CancellationToken cancellationToken) => paddle.CheckAvailabilityAsync(cancellationToken);
}
