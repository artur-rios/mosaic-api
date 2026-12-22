namespace ArturRios.Mosaic.Infrastructure.Http;

/// <summary>
///     Reads a response body up to a size, so an outside service cannot make the server buffer an unbounded
///     answer (IR-04).
/// </summary>
public static class BoundedContent
{
    /// <summary>
    ///     The body's bytes, or <see langword="null" /> when it is larger than <paramref name="maximumBytes" />,
    ///     whether its <c>Content-Length</c> says so up front or the stream turns out longer.
    /// </summary>
    public static async Task<byte[]?> ReadAsync(HttpContent content, long maximumBytes, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength > maximumBytes)
        {
            return null;
        }

        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        long total = 0;
        int read;

        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            total += read;

            if (total > maximumBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }
}
