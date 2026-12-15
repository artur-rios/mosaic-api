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
///     The account's subscription (System Requirements Document §5.7): reading it, as the app does after a checkout and
///     whenever <c>SubscriptionChanged</c> arrives (UC-72 AF-03).
/// </summary>
/// <remarks>The account is the one the device's access token names; the answer is never stored by a cache.</remarks>
[Route("api/subscription")]
public class SubscriptionController(QueryMediator queries) : Controller
{
    /// <summary>
    ///     <c>GET /api/subscription</c>: whether the server takes payments, the account's subscription (plan, period,
    ///     status, whether uploads are accepted, the end of the period paid, a scheduled change, Pix), the first payment's
    ///     time, the vault's deletion date, and the stored bytes against the quota and item limit; 401 without a valid
    ///     access token, 403 for an agent device.
    /// </summary>
    [HttpGet]
    [Route("")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<SubscriptionQueryOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<SubscriptionQueryOutput>>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<DataOutput<SubscriptionQueryOutput>>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get()
    {
        var device = HttpContext.GetUser<DeviceSessionUser>()!;

        var output = await queries.ExecuteQueryAsync<GetSubscriptionQuery, SubscriptionQueryOutput>(
            new GetSubscriptionQuery { AccountId = device.AccountId, DeviceKind = device.Kind },
            HttpContext.RequestAborted);

        return output.ToActionResult(statusMap: SubscriptionMessageMap.Statuses).Result!;
    }
}
