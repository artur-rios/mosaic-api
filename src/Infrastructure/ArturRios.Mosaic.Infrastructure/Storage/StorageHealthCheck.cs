using ArturRios.Mosaic.Shared.Health;

namespace ArturRios.Mosaic.Infrastructure.Storage;

/// <summary>Whether the storage volume can be written to. Required: without it no content can be stored.</summary>
public sealed class StorageHealthCheck(VolumeContentStorage storage) : IServiceHealthCheck
{
    public string Name => "storage";

    public bool IsRequired => true;

    public async Task<string> CheckAsync(CancellationToken cancellationToken) =>
        await storage.IsWritableAsync(cancellationToken) ? HealthStatuses.Healthy : HealthStatuses.Unhealthy;
}
