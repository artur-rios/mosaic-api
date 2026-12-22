using ArturRios.Mediator.Query;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.WebApi.Filters;
using ArturRios.Mosaic.WebApi.Security;
using ArturRios.Output;
using ArturRios.Util.WebApi.AspNetCore;
using ArturRios.Util.WebApi.Security.Extensions;
using Microsoft.AspNetCore.Mvc;

namespace ArturRios.Mosaic.WebApi.Controllers;

/// <summary>
///     The change feed (System Requirements Document §5.5, UC-15 step 5, AF-02, AF-03): what changed in the vault since a
///     revision, which a device reads when it is told <c>ItemsChanged</c>, when it reconnects and when it starts.
/// </summary>
[Route("api/changes")]
public class ChangesController(QueryMediator queries) : Controller
{
    /// <summary>
    ///     <c>GET /api/changes?since=&amp;limit=</c> (FR-SY-09, FR-SY-11, FR-SY-22): <c>{ changes, cursor, more }</c>, the
    ///     items whose current revision is newer than <c>since</c> (0 when absent), oldest first, at most <c>limit</c> of
    ///     them (500 when absent, 1000 at most), each <c>{ id, revision, contentKeyId, size, trashedAt, updatedAt }</c>; the
    ///     next page starts from <c>cursor</c> while <c>more</c>. An agent device sees only its projects' items. 400 for a
    ///     cursor or a limit out of range; 401 without a valid access token; 410 with <c>vaultDeletedAt</c> when the server
    ///     deleted the vault after its subscription ended (UC-76), until a device uploads it again.
    /// </summary>
    [RefusedOnceMoved]
    [HttpGet]
    [Route("")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<ChangesQueryOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<ChangesQueryOutput>>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<ChangesQueryOutput>>(StatusCodes.Status410Gone)]
    public async Task<IActionResult> List([FromQuery] long since = 0, [FromQuery] int limit = GetChangesQuery.DefaultLimit)
    {
        var device = HttpContext.GetUser<DeviceSessionUser>()!;

        var output = await queries.ExecuteQueryAsync<GetChangesQuery, ChangesQueryOutput>(
            new GetChangesQuery
            {
                AccountId = device.AccountId,
                DeviceId = device.DeviceId,
                DeviceKind = device.Kind,
                Since = since,
                Limit = limit
            }, HttpContext.RequestAborted);

        return output.ToActionResult(statusMap: ItemMessageMap.Statuses).Result!;
    }
}
