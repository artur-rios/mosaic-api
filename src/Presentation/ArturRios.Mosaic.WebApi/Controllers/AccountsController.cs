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
///     The account endpoints (System Requirements Document §5.2): reading the calling device's account (UC-07), and
///     closing it (UC-08).
/// </summary>
/// <remarks>
///     The account is the one the device's access token names: the request carries nothing else that names one, so a
///     device reads and closes only its own. The answers hold personal data, so they are never stored by a cache, and
///     never logged; neither is a closure's body, which holds a password, a code or a Google token (NFR-10).
/// </remarks>
[Route("api/accounts")]
public class AccountsController(QueryMediator queries, CommandMediator commands) : Controller
{
    /// <summary>
    ///     <c>GET /api/accounts/me</c> (UC-07, FR-AC-14): the identity's name and email, the account's creation date, its
    ///     plan on a server that takes payments (none on one without), its stored bytes against its quota, and its item
    ///     limit (UC-23 AF-01); 401 without a valid access token, 403 for an agent device.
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

    /// <summary>
    ///     <c>DELETE /api/accounts/me</c> (UC-08, FR-AC-15): closes the calling device's account after a fresh
    ///     re-authentication through Heimdall, given in the body: <c>{ password }</c>, then, when Heimdall asks for a second
    ///     factor, <c>{ challengeToken, code | recoveryCode }</c>; or <c>{ idToken, nonce }</c> from Google. 200 when the
    ///     account is closed, or with the challenge to answer; 400 without exactly one way of re-authenticating; 403 for a
    ///     failed re-authentication (AF-01) and for an agent device; 409 when the account has no email to sign in with yet;
    ///     429 for too many attempts; 503 when Heimdall or the subscription's cancellation is unavailable (AF-03). Nothing
    ///     is deleted unless it answers that the account is closed.
    /// </summary>
    [HttpDelete]
    [Route("me")]
    [RequestSizeLimit(AuthController.MaximumBodyBytes)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<CloseAccountCommandOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<CloseAccountCommandOutput>>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<CloseAccountCommandOutput>>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<DataOutput<CloseAccountCommandOutput>>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<DataOutput<CloseAccountCommandOutput>>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<DataOutput<CloseAccountCommandOutput>>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Close([FromBody] CloseAccountCommand? command)
    {
        if (Request.ContentLength > AuthController.MaximumBodyBytes)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge,
                DataOutput<object?>.New.WithError(AuthController.BodyTooLarge));
        }

        var device = HttpContext.GetUser<DeviceSessionUser>()!;
        command ??= new CloseAccountCommand();
        command.AccountId = device.AccountId;
        command.DeviceKind = device.Kind;

        // Not with the request's token: a closure that has begun deletes everything or nothing, even if the device stops
        // waiting.
        var output = await commands.ExecuteCommandAsync<CloseAccountCommand, CloseAccountCommandOutput>(command,
            CancellationToken.None);

        if (output is IRateLimitedOutput limited)
        {
            Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(limited.RetryAfter.TotalSeconds))
                .ToString(CultureInfo.InvariantCulture);
        }

        return output.ToActionResult(statusMap: AccountMessageMap.Statuses).Result!;
    }
}
