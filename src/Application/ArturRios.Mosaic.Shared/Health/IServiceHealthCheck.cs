namespace ArturRios.Mosaic.Shared.Health;

/// <summary>
///     One dependency of the server whose health the reports include (Operations &amp; Infrastructure Document
///     §5). A new dependency is checked by registering another implementation.
/// </summary>
public interface IServiceHealthCheck
{
    /// <summary>The name the reports give the check, such as <c>database</c>.</summary>
    string Name { get; }

    /// <summary>
    ///     Whether the server cannot work without the dependency. Required checks are the public
    ///     <c>/healthcheck</c>'s, and one that fails makes the server unhealthy; the others appear only in
    ///     <c>/internal/health</c>, and one that fails makes the server degraded.
    /// </summary>
    bool IsRequired { get; }

    /// <summary>
    ///     Asks the dependency how it is doing, returning one of <see cref="HealthStatuses" />. A failure to
    ///     reach it may be thrown: the report counts it as <see cref="HealthStatuses.Unhealthy" />.
    /// </summary>
    Task<string> CheckAsync(CancellationToken cancellationToken);
}
