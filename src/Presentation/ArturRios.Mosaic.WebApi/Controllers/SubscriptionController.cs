using System.Globalization;
using ArturRios.Mediator.Command;
using ArturRios.Mediator.Query;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Mosaic.WebApi.Security;
using ArturRios.Output;
using ArturRios.Util.WebApi.AspNetCore;
using ArturRios.Util.WebApi.Security.Extensions;
using Microsoft.AspNetCore.Mvc;

namespace ArturRios.Mosaic.WebApi.Controllers;

/// <summary>
///     The account's subscription (System Requirements Document §5.7): reading it, as the app does after a checkout and
///     whenever <c>SubscriptionChanged</c> arrives (UC-72 AF-03), and starting a checkout for a plan (UC-72 step 2).
/// </summary>
/// <remarks>The account is the one the device's access token names; the answers are never stored by a cache.</remarks>
[Route("api/subscription")]
public class SubscriptionController(QueryMediator queries, CommandMediator commands) : Controller
{
    /// <summary>The largest body accepted: a plan and a period, which are far shorter.</summary>
    public const int MaximumCheckoutBodyBytes = 4 * 1024;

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

    /// <summary>
    ///     <c>POST /api/subscription/checkout</c> with <c>{ plan, period }</c> (UC-72 step 2, FR-BL-03): Paddle's
    ///     transaction for the plan's price, carrying the account's public identifier alone, and <c>checkoutUrl</c>, the
    ///     address of Paddle's checkout the app opens. 400 for a plan or period the server does not sell; 401 without a
    ///     valid access token; 403 for an agent device; 404 with payments off; 409 while the account's subscription is live
    ///     (AF-04); 429 with <c>Retry-After</c> past the account's budget; 503 when Paddle cannot be reached; 413 for a body
    ///     over its limit.
    /// </summary>
    [HttpPost]
    [Route("checkout")]
    [RequestSizeLimit(MaximumCheckoutBodyBytes)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<StartCheckoutCommandOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<StartCheckoutCommandOutput>>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<StartCheckoutCommandOutput>>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<DataOutput<StartCheckoutCommandOutput>>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<DataOutput<StartCheckoutCommandOutput>>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType<DataOutput<StartCheckoutCommandOutput>>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<DataOutput<StartCheckoutCommandOutput>>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> StartCheckout([FromBody] StartCheckoutCommand? command)
    {
        if (Request.ContentLength > MaximumCheckoutBodyBytes)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge,
                DataOutput<object?>.New.WithError(AuthController.BodyTooLarge));
        }

        var device = HttpContext.GetUser<DeviceSessionUser>()!;
        command ??= new StartCheckoutCommand();
        command.AccountId = device.AccountId;
        command.DeviceKind = device.Kind;

        var output = await commands.ExecuteCommandAsync<StartCheckoutCommand, StartCheckoutCommandOutput>(command,
            HttpContext.RequestAborted);

        if (output is IRateLimitedOutput limited)
        {
            Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(limited.RetryAfter.TotalSeconds))
                .ToString(CultureInfo.InvariantCulture);
        }

        return output.ToActionResult(statusMap: SubscriptionMessageMap.Statuses).Result!;
    }
}
