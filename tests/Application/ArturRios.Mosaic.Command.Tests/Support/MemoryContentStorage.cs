using System.Collections.Concurrent;
using ArturRios.Mosaic.Shared.Storage;

namespace ArturRios.Mosaic.Command.Tests.Support;

/// <summary>An <see cref="IContentStorage" /> in memory, which the sync handlers' tests read back.</summary>
public sealed class MemoryContentStorage : IContentStorage
{
    public ConcurrentDictionary<string, byte[]> Contents { get; } = new(StringComparer.Ordinal);

    public async Task WriteAsync(string key, Stream content, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        Contents[key] = buffer.ToArray();
    }

    public Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken) =>
        Task.FromResult<Stream?>(Contents.TryGetValue(key, out var bytes) ? new MemoryStream(bytes) : null);

    public Task<bool> DeleteAsync(string key, CancellationToken cancellationToken) =>
        Task.FromResult(Contents.TryRemove(key, out _));

    public Task<bool> ExistsAsync(string key, CancellationToken cancellationToken) =>
        Task.FromResult(Contents.ContainsKey(key));

    public Task<int> DeleteAllAsync(string prefix, CancellationToken cancellationToken)
    {
        var removed = Contents.Keys.Where(key => key.StartsWith($"{prefix}/", StringComparison.Ordinal)).ToList();

        foreach (var key in removed)
        {
            Contents.TryRemove(key, out _);
        }

        return Task.FromResult(removed.Count);
    }
}
