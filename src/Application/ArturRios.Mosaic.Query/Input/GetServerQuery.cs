using ArturRios.Mediator.Query;

namespace ArturRios.Mosaic.Query.Input;

/// <summary>
///     What this server offers (UC-71, FR-BL-01, FR-BL-14): <c>GET /api/server</c>, anonymous. Whether it takes payments
///     and, when it does, the plans with their limits and prices; when it does not, its own limits.
/// </summary>
public class GetServerQuery : BaseQuery;
