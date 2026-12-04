using ArturRios.Mediator.Query;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.WebApi.Security;
using ArturRios.Output;
using ArturRios.Util.WebApi.AspNetCore;
using ArturRios.Util.WebApi.Security.Extensions;
using Microsoft.AspNetCore.Mvc;

namespace ArturRios.Mosaic.WebApi.Controllers;

/// <summary>
///     The account endpoints (System Requirements Document §5.2): reading the calling device's account (UC-07).
/// </summary>
/// <remarks>
///     The account is the one the device's access token names: the request carries nothing else, so a device reads only
///     its own. The answer holds personal data, so it is never stored by a cache, and never logged.
/// </remarks>
[Route("api/accounts")]
public class AccountsController(QueryMediator queries) : Controller
{
    /// <summary>
    ///     <c>GET /api/accounts/me</c> (UC-07, FR-AC-14): the identity's name and email, the account's creation date, its
    ///     plan on a server that takes payments (none on one without), and its stored bytes against its quota; 401
    ///     without a valid access token, 403 for an agent device.
    /// </summary>
    [HttpGet]
    [Route("me")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<AccountQueryOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<AccountQueryOutput>>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<DataOutput<AccountQueryOutput>>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Me()
    {
        var device = HttpContext.GetUser<DeviceSessionUser>()!;

        var output = await queries.ExecuteQueryAsync<GetAccountQuery, AccountQueryOutput>(
            new GetAccountQuery { AccountId = device.AccountId, DeviceKind = device.Kind }, HttpContext.RequestAborted);

        return output.ToActionResult(statusMap: AccountMessageMap.Statuses).Result!;
    }
}
