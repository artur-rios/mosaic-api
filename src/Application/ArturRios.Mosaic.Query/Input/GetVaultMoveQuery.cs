using ArturRios.Mediator.Query;

namespace ArturRios.Mosaic.Query.Input;

/// <summary>
///     Where the calling device's vault was moved (UC-55 step 5): <c>GET /api/vault/move</c>, and what the server answers
///     the change feed and every write with once it was. The account comes from the device's access token.
/// </summary>
public class GetVaultMoveQuery : BaseQuery
{
    public Guid AccountId { get; init; }
}
