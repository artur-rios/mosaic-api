using ArturRios.Mediator.Query;

namespace ArturRios.Mosaic.Query.Input;

/// <summary>
///     The server's health (Operations &amp; Infrastructure Document §5): the required checks alone for the public
///     <c>/healthcheck</c>, or every check for <c>/internal/health</c>.
/// </summary>
public class GetHealthReportQuery : BaseQuery
{
    /// <summary>Whether the checks the server can work without (Heimdall, the payment provider) are run too.</summary>
    public bool IncludeOptional { get; init; }
}
