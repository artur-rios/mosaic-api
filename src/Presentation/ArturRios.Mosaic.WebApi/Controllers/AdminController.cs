using System.Globalization;
using ArturRios.Mediator.Command;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Mosaic.WebApi.Security;
using ArturRios.Output;
using ArturRios.Util.WebApi.AspNetCore;
using ArturRios.Util.WebApi.Security.Extensions;
using Microsoft.AspNetCore.Mvc;

namespace ArturRios.Mosaic.WebApi.Controllers;

/// <summary>
///     The Owner's grants (System Requirements Document §5.7, UC-77, FR-BL-11): granting an account a plan for free, until
///     a date or with no end, and removing a grant.
/// </summary>
/// <remarks>
///     <para>
///         Each asks for a full device's session, as every endpoint does, and on top of it for the Owner's
///         re-authentication in its body, made afresh on every request: the password, signed in with at Heimdall without a
///         scope under the email the calling account keeps, or the answer to the challenge that password was answered
///         with, sent back to the same endpoint (no state is kept between the two). Only a Scope Admin of Mosaic's scope
///         whose identity the account belongs to passes; the device's session alone grants nothing (FR-AC-11 cannot be
///         checked on renewal).
///     </para>
///     <para>
///         A refusal names its code in <c>data.refusal.code</c>. A failed re-authentication is a 403, never a 401, which
///         would read as the device's own session having ended. Nothing about the accounts or identities is logged, and
///         the answers are never cached.
///     </para>
/// </remarks>
[Route("api/admin/grants")]
public class AdminController(CommandMediator commands) : Controller
{
    /// <summary>The largest body accepted: an email, a plan, a date and a password or a challenge's answer.</summary>
    public const int MaximumBodyBytes = 16 * 1024;

    /// <summary>
    ///     <c>POST /api/admin/grants</c> with <c>{ email, plan, endsAt?, password | challengeToken + code | recoveryCode }</c>
    ///     (UC-77 steps 1–3): the account the email names has <c>plan</c> (<c>Sync</c>, <c>SyncPlus</c> or <c>SyncPro</c>)
    ///     until <c>endsAt</c>, or with no end; its devices are told <c>SubscriptionChanged</c>. 200 with the subscription
    ///     and what the grant replaced, or with a two-factor challenge to send back with its code; 400 for a plan, an end or
    ///     a re-authentication that cannot be; 401 without a valid access token; 403 for an agent device or a caller who is
    ///     not the Owner (<c>not-owner</c>, <c>credentials-wrong</c>, <c>code-wrong</c>, <c>challenge-expired</c>); 404 with
    ///     payments off or for an email no account has; 409 while the account pays for a plan the payment provider may
    ///     still bill (<c>paid-subscription-live</c>) or when two accounts keep the email; 429 with <c>Retry-After</c>; 503
    ///     when Heimdall cannot be reached.
    /// </summary>
    [HttpPost]
    [Route("")]
    [RequestSizeLimit(MaximumBodyBytes)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<GrantPlanCommandOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<GrantPlanCommandOutput>>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<GrantPlanCommandOutput>>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<DataOutput<GrantPlanCommandOutput>>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<DataOutput<GrantPlanCommandOutput>>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType<DataOutput<GrantPlanCommandOutput>>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<DataOutput<GrantPlanCommandOutput>>(StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> Grant([FromBody] GrantPlanCommand? command) =>
        ExecuteAsync<GrantPlanCommand, GrantPlanCommandOutput>(command ?? new GrantPlanCommand());

    /// <summary>
    ///     <c>POST /api/admin/grants/removal</c> with <c>{ email, password | challengeToken + code | recoveryCode }</c>
    ///     (UC-77 step 4): the account's grant ends now, as any subscription ends (UC-76), and its devices are told
    ///     <c>SubscriptionChanged</c>. 200 with the ended subscription and when the server deletes the vault, or with a
    ///     challenge; 409 when the account has no grant (<c>no-grant</c>); the other answers as granting's.
    /// </summary>
    [HttpPost]
    [Route("removal")]
    [RequestSizeLimit(MaximumBodyBytes)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<RemoveGrantCommandOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<RemoveGrantCommandOutput>>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<RemoveGrantCommandOutput>>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<DataOutput<RemoveGrantCommandOutput>>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<DataOutput<RemoveGrantCommandOutput>>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType<DataOutput<RemoveGrantCommandOutput>>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<DataOutput<RemoveGrantCommandOutput>>(StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> Remove([FromBody] RemoveGrantCommand? command) =>
        ExecuteAsync<RemoveGrantCommand, RemoveGrantCommandOutput>(command ?? new RemoveGrantCommand());

    private async Task<IActionResult> ExecuteAsync<TCommand, TOutput>(TCommand command)
        where TCommand : OwnerCommand
        where TOutput : OwnerCommandOutput
    {
        if (Request.ContentLength > MaximumBodyBytes)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge,
                DataOutput<object?>.New.WithError(AuthController.BodyTooLarge));
        }

        // The account and the device's kind come from the access token, never from the body.
        var device = HttpContext.GetUser<DeviceSessionUser>()!;
        command.AccountId = device.AccountId;
        command.DeviceKind = device.Kind;

        var output = await commands.ExecuteCommandAsync<TCommand, TOutput>(command, HttpContext.RequestAborted);

        if (output is IRateLimitedOutput limited)
        {
            Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(limited.RetryAfter.TotalSeconds))
                .ToString(CultureInfo.InvariantCulture);
        }

        return output.ToActionResult(statusMap: AdminMessageMap.Statuses).Result!;
    }
}
