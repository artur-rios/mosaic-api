namespace ArturRios.Mosaic.Shared.Storage;

/// <summary>
///     Where the server keeps the encrypted contents of revisions (Operations &amp; Infrastructure Document,
///     IR-05; Technology Stack Document §4). The first implementation writes to the volume
///     <c>MOSAIC_STORAGE_PATH</c> names; other implementations (object storage) can be added behind it.
/// </summary>
/// <remarks>
///     <para>
///         A key names one stored content. It is one or more segments joined by <c>/</c>, each made of ASCII
///         letters, digits, <c>-</c> and <c>_</c>, at most 255 characters in all: nothing a caller can use to
///         leave the storage, such as <c>..</c>, a rooted path or a backslash. Any other key is refused with an
///         <see cref="ArgumentException" />.
///     </para>
///     <para>
///         The contents are already encrypted on the devices; the storage never sees plaintext and never logs
///         what it holds.
///     </para>
/// </remarks>
public interface IContentStorage
{
    /// <summary>
    ///     Stores <paramref name="content" /> under <paramref name="key" />, replacing what was there. Atomic: a
    ///     reader sees the previous content or the whole new one, never part of it.
    /// </summary>
    Task WriteAsync(string key, Stream content, CancellationToken cancellationToken);

    /// <summary>Opens the content stored under <paramref name="key" />, or returns <see langword="null" /> when there is none.</summary>
    Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken);

    /// <summary>Removes the content stored under <paramref name="key" />, returning whether there was one.</summary>
    Task<bool> DeleteAsync(string key, CancellationToken cancellationToken);

    /// <summary>Whether a content is stored under <paramref name="key" />.</summary>
    Task<bool> ExistsAsync(string key, CancellationToken cancellationToken);

    /// <summary>
    ///     Removes every content whose key lies under <paramref name="prefix" />, itself a key: <c>items/a</c> holds
    ///     <c>items/a/b</c>. Answers how many were removed; none is an answer too.
    /// </summary>
    Task<int> DeleteAllAsync(string prefix, CancellationToken cancellationToken);
}
