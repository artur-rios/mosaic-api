using System.Text.RegularExpressions;
using ArturRios.Mosaic.Shared.Storage;

namespace ArturRios.Mosaic.Infrastructure.Storage;

/// <summary>
///     <see cref="IContentStorage" /> over a directory: the storage volume <c>MOSAIC_STORAGE_PATH</c> names
///     (IR-05). Each key is a file under it.
/// </summary>
/// <remarks>
///     <para>
///         <b>No way out.</b> A key is checked against the format <see cref="IContentStorage" /> documents, and
///         the path it resolves to is checked again to lie under the root, so neither <c>..</c> nor a rooted or
///         drive-qualified key can reach a file outside the volume.
///     </para>
///     <para>
///         <b>Atomic writes.</b> A content is written to a temporary file beside its destination, flushed to
///         the disk, and renamed over the destination, which replaces it in one step: a reader opens either
///         the old file or the whole new one. Temporary names begin with a dot, which no key can, so a
///         temporary file is never mistaken for a content, and one left by a crash is never served.
///     </para>
/// </remarks>
public sealed partial class VolumeContentStorage(StorageOptions options) : IContentStorage
{
    private const int MaximumKeyLength = 255;
    private const string TemporaryPrefix = ".tmp-";

    private readonly string _root = Path.TrimEndingDirectorySeparator(options.RootPath);

    /// <summary>Creates the volume's directory when it does not exist yet, so a fresh volume works at once.</summary>
    public void EnsureRootExists() => Directory.CreateDirectory(_root);

    public async Task WriteAsync(string key, Stream content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);

        var path = PathOf(key);
        var directory = Path.GetDirectoryName(path)!;

        if (!string.Equals(directory, _root, StringComparison.Ordinal))
        {
            Directory.CreateDirectory(directory);
        }

        var temporary = Path.Combine(directory, $"{TemporaryPrefix}{Guid.NewGuid():N}");

        try
        {
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                             81920, FileOptions.Asynchronous))
            {
                await content.CopyToAsync(file, cancellationToken);
                await file.FlushAsync(cancellationToken);
                file.Flush(flushToDisk: true);
            }

            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            File.Delete(temporary);

            throw;
        }
    }

    public Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken)
    {
        var path = PathOf(key);

        try
        {
            Stream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                81920, FileOptions.Asynchronous);

            return Task.FromResult<Stream?>(stream);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return Task.FromResult<Stream?>(null);
        }
    }

    public Task<bool> DeleteAsync(string key, CancellationToken cancellationToken)
    {
        var path = PathOf(key);

        if (!File.Exists(path))
        {
            return Task.FromResult(false);
        }

        File.Delete(path);

        return Task.FromResult(true);
    }

    public Task<bool> ExistsAsync(string key, CancellationToken cancellationToken) =>
        Task.FromResult(File.Exists(PathOf(key)));

    public Task<int> DeleteAllAsync(string prefix, CancellationToken cancellationToken)
    {
        var directory = PathOf(prefix);

        if (!Directory.Exists(directory))
        {
            return Task.FromResult(0);
        }

        var count = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Count(path => !Path.GetFileName(path).StartsWith(TemporaryPrefix, StringComparison.Ordinal));
        Directory.Delete(directory, recursive: true);

        return Task.FromResult(count);
    }

    /// <summary>
    ///     Whether the volume can be written to: a probe file is written and removed. Used by the health
    ///     check, and never creates the volume's directory, so a volume that went away shows as unhealthy.
    /// </summary>
    public async Task<bool> IsWritableAsync(CancellationToken cancellationToken)
    {
        if (!Directory.Exists(_root))
        {
            return false;
        }

        var probe = Path.Combine(_root, $"{TemporaryPrefix}health-{Guid.NewGuid():N}");

        try
        {
            await File.WriteAllBytesAsync(probe, [0], cancellationToken);

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            DeleteQuietly(probe);
        }
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The volume went away under the probe: the health check already says so.
        }
    }

    /// <summary>The file a key names, after checking the key cannot leave the volume.</summary>
    /// <exception cref="ArgumentException">The key is not of the documented format.</exception>
    public string PathOf(string key)
    {
        if (string.IsNullOrEmpty(key) || key.Length > MaximumKeyLength || !KeyFormat().IsMatch(key))
        {
            throw new ArgumentException(
                "A storage key is one or more segments of letters, digits, '-' and '_', joined by '/'.", nameof(key));
        }

        var path = Path.GetFullPath(Path.Combine(_root, key.Replace('/', Path.DirectorySeparatorChar)));

        // The format already keeps a key inside; this holds the line should the format ever be loosened.
        if (!path.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new ArgumentException("A storage key must name a file inside the storage.", nameof(key));
        }

        return path;
    }

    [GeneratedRegex("^[A-Za-z0-9_-]+(/[A-Za-z0-9_-]+)*$")]
    private static partial Regex KeyFormat();
}
