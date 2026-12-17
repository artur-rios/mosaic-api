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
///     whenever <c>SubscriptionChanged</c> arrives (UC-72 AF-03), starting a checkout for a plan (UC-72 step 2), and
///     changing the plan, previewing the change first and keeping the plan instead (UC-73), and opening the payment
///     provider's customer area (UC-74).
/// </summary>
/// <remarks>The account is the one the device's access token names; the answers are never stored by a cache.</remarks>
[Route("api/subscription")]
public class SubscriptionController(QueryMediator queries, CommandMediator commands) : Controller
{
    /// <summary>The largest body accepted: a plan and a period, which are far shorter.</summary>
    public const int MaximumCheckoutBodyBytes = 4 * 1024;

    /// <summary>
    ///     <c>GET /api/subscription</c>: whether the server takes payments, the account's subscription (plan, period,
    ///     status, whether uploads are accepted, the end of the period paid, a scheduled change), the vault's deletion
    ///     date, and the stored bytes against the quota and item limit; 401 without a valid access token, 403 for an agent
    ///     device.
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
    ///     <c>POST /api/subscription/checkout</c> with <c>{ plan, period }</c> (UC-72 step 2, FR-BL-03): the payment
    ///     provider's checkout for the plan's price (<c>checkoutId</c>), carrying the account's public identifier alone, and
    ///     <c>checkoutUrl</c>, the address of its page the app opens. 400 for a plan or period the server does not sell;
    ///     401 without a valid access token; 403 for an agent device; 404 with payments off; 409 while the account's
    ///     subscription is live (AF-04), or suspended for a payment overdue, which is paid in the customer area; 429 with
    ///     <c>Retry-After</c> past the account's budget; 503 when the provider cannot be reached or refuses; 413 for a body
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

    /// <summary>
    ///     <c>POST /api/subscription/change/preview</c> with <c>{ plan, period }</c> (UC-73 step 1): when the change applies
    ///     (<c>Now</c>, or <c>Renewal</c> with <c>effectiveAt</c>) and the new plan's <c>price</c> for its period, in every
    ///     currency the payment provider sells it in (null while its prices could not be read). Refused as the change is,
    ///     with <c>refusal</c> naming why. It asks the provider nothing and spends no budget.
    /// </summary>
    [HttpPost]
    [Route("change/preview")]
    [RequestSizeLimit(MaximumCheckoutBodyBytes)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<PreviewPlanChangeQueryOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<PreviewPlanChangeQueryOutput>>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<PreviewPlanChangeQueryOutput>>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<DataOutput<PreviewPlanChangeQueryOutput>>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<DataOutput<PreviewPlanChangeQueryOutput>>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType<DataOutput<PreviewPlanChangeQueryOutput>>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<DataOutput<PreviewPlanChangeQueryOutput>>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> PreviewChange([FromBody] PreviewPlanChangeQuery? query)
    {
        if (Request.ContentLength > MaximumCheckoutBodyBytes)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge,
                DataOutput<object?>.New.WithError(AuthController.BodyTooLarge));
        }

        var device = HttpContext.GetUser<DeviceSessionUser>()!;
        query ??= new PreviewPlanChangeQuery();
        query.AccountId = device.AccountId;
        query.DeviceKind = device.Kind;

        var output = await queries.ExecuteQueryAsync<PreviewPlanChangeQuery, PreviewPlanChangeQueryOutput>(query,
            HttpContext.RequestAborted);

        return Answer(output);
    }

    /// <summary>
    ///     <c>POST /api/subscription/change</c> with <c>{ plan, period }</c> (UC-73, FR-BL-05, FR-BL-06): the payment
    ///     provider applies a longer period, or a bigger plan within the period, at once (<c>when</c> <c>Now</c>; its event
    ///     applies the plan), and schedules a shorter period, or a smaller plan within the period, for the renewal
    ///     (<c>Renewal</c>, with the subscription). 400 for a plan or period the server does not sell; 401 without a valid
    ///     access token; 403 for an agent device; 404 with payments off; 409 with <c>refusal</c> naming why (no paid
    ///     subscription, a grant, past due, unpaid, cancelled, a change already scheduled, the current plan, data that does
    ///     not fit the smaller plan with how much to delete, or <c>change-refused</c> when the provider refused it, as for
    ///     a declined card); 429 with <c>Retry-After</c>; 503 (<c>billing-unavailable</c>) when the provider cannot be
    ///     reached; 413 for a body over its limit.
    /// </summary>
    [HttpPost]
    [Route("change")]
    [RequestSizeLimit(MaximumCheckoutBodyBytes)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<ChangePlanCommandOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<ChangePlanCommandOutput>>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<ChangePlanCommandOutput>>(StatusCodes.Status402PaymentRequired)]
    [ProducesResponseType<DataOutput<ChangePlanCommandOutput>>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<DataOutput<ChangePlanCommandOutput>>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<DataOutput<ChangePlanCommandOutput>>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType<DataOutput<ChangePlanCommandOutput>>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<DataOutput<ChangePlanCommandOutput>>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Change([FromBody] ChangePlanCommand? command)
    {
        if (Request.ContentLength > MaximumCheckoutBodyBytes)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge,
                DataOutput<object?>.New.WithError(AuthController.BodyTooLarge));
        }

        var device = HttpContext.GetUser<DeviceSessionUser>()!;
        command ??= new ChangePlanCommand();
        command.AccountId = device.AccountId;
        command.DeviceKind = device.Kind;

        var output = await commands.ExecuteCommandAsync<ChangePlanCommand, ChangePlanCommandOutput>(command,
            HttpContext.RequestAborted);

        return Answer(output);
    }

    /// <summary>
    ///     <c>DELETE /api/subscription/change</c> (UC-73 AF-04): keeps the plan, asking the payment provider to keep the
    ///     current plan and period, which drops the change it scheduled, then clearing the server's record of it; the same
    ///     answer, asking nothing, when nothing is scheduled. 401, 403 and 404 as the change; 409 with <c>refusal</c>
    ///     (<c>change-refused</c>) when the provider refuses; 429; 503 (<c>billing-unavailable</c>) when the provider cannot
    ///     be reached, the change staying scheduled.
    /// </summary>
    [HttpDelete]
    [Route("change")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<KeepPlanCommandOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<KeepPlanCommandOutput>>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<DataOutput<KeepPlanCommandOutput>>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<DataOutput<KeepPlanCommandOutput>>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<DataOutput<KeepPlanCommandOutput>>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<DataOutput<KeepPlanCommandOutput>>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Keep()
    {
        var device = HttpContext.GetUser<DeviceSessionUser>()!;

        var output = await commands.ExecuteCommandAsync<KeepPlanCommand, KeepPlanCommandOutput>(
            new KeepPlanCommand { AccountId = device.AccountId, DeviceKind = device.Kind }, HttpContext.RequestAborted);

        return Answer(output);
    }

    /// <summary>
    ///     <c>POST /api/subscription/portal</c> (UC-74 step 1, FR-BL-08): a session of the payment provider's customer area
    ///     for the account's paid subscription, created with the provider's identifier of its customer alone: its
    ///     <c>url</c>, where the User sees the invoices, changes the card, pays a bill overdue and cancels. The link lets its
    ///     holder in for a while: it is never logged or stored. 401 without a valid access token; 403 for an agent device;
    ///     404 with payments off; 409 without a paid subscription to manage (none, a grant, or one that ended); 429 with
    ///     <c>Retry-After</c> past the account's budget; 503 when the provider cannot be reached or answers no usable link.
    /// </summary>
    [HttpPost]
    [Route("portal")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<OpenPortalCommandOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<OpenPortalCommandOutput>>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<DataOutput<OpenPortalCommandOutput>>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<DataOutput<OpenPortalCommandOutput>>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<DataOutput<OpenPortalCommandOutput>>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<DataOutput<OpenPortalCommandOutput>>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> OpenPortal()
    {
        var device = HttpContext.GetUser<DeviceSessionUser>()!;

        var output = await commands.ExecuteCommandAsync<OpenPortalCommand, OpenPortalCommandOutput>(
            new OpenPortalCommand { AccountId = device.AccountId, DeviceKind = device.Kind }, HttpContext.RequestAborted);

        return Answer(output);
    }

    /// <summary>The answer of <paramref name="output" />, with <c>Retry-After</c> when it was refused for its rate.</summary>
    private IActionResult Answer<T>(DataOutput<T?> output) where T : class
    {
        if (output is IRateLimitedOutput limited)
        {
            Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(limited.RetryAfter.TotalSeconds))
                .ToString(CultureInfo.InvariantCulture);
        }

        return output.ToActionResult(statusMap: SubscriptionMessageMap.Statuses).Result!;
    }
}
