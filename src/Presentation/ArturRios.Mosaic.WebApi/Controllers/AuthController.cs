using System.Globalization;
using ArturRios.Mediator.Command;
using ArturRios.Mediator.Query;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Mosaic.WebApi.RateLimiting;
using ArturRios.Output;
using ArturRios.Util.WebApi.AspNetCore;
using ArturRios.Util.WebApi.Security.Attributes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ArturRios.Mosaic.WebApi.Controllers;

/// <summary>
///     The identity endpoints (System Requirements Document §5.1), relayed to Heimdall in Mosaic's scope. Anonymous
///     and limited per address; a 429 says how long to wait in <c>Retry-After</c>.
/// </summary>
/// <remarks>
///     Every answer is Mosaic's: Heimdall's text never reaches the app (FR-AC-17), and Heimdall unavailable or
///     answering unexpectedly is a 503. No body is logged (NFR-10). A body declared over
///     <see cref="MaximumBodyBytes" /> is refused with 413 before it is read, and one sent without a length is not
///     read past that limit (<see cref="RequestSizeLimitAttribute" />).
/// </remarks>
[Route("api/auth")]
public class AuthController(QueryMediator queries, CommandMediator commands) : Controller
{
    /// <summary>The largest body accepted: a registration with its two public keys is well under a kilobyte.</summary>
    public const int MaximumBodyBytes = 16 * 1024;

    public const string BodyTooLarge = "The request is too large.";

    /// <summary>
    ///     <c>POST /api/auth/invitations/check</c> (UC-01 step 2, FR-AC-02): whether an invitation code can be used,
    ///     and nothing more.
    /// </summary>
    [HttpPost]
    [Route("invitations/check")]
    [AllowAnonymous]
    [RequestSizeLimit(MaximumBodyBytes)]
    [EnableRateLimiting(RateLimitingConfiguration.AnonymousAddressPolicy)]
    [ProducesResponseType<DataOutput<CheckInvitationQueryOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<DataOutput<CheckInvitationQueryOutput>>(StatusCodes.Status503ServiceUnavailable)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status413PayloadTooLarge)]
    public async Task<IActionResult> CheckInvitation([FromBody] CheckInvitationQuery? query)
    {
        if (Request.ContentLength > MaximumBodyBytes)
        {
            return TooLarge();
        }

        var output = await queries.ExecuteQueryAsync<CheckInvitationQuery, CheckInvitationQueryOutput>(
            query ?? new CheckInvitationQuery(), HttpContext.RequestAborted);

        return Answer(output);
    }

    /// <summary>
    ///     <c>POST /api/auth/register</c> (UC-01 steps 4–5, FR-AC-01, FR-AC-08, FR-AC-09): registers with an
    ///     invitation, then signs the device in with its public keys; 201 with its device session.
    /// </summary>
    [HttpPost]
    [Route("register")]
    [AllowAnonymous]
    [RequestSizeLimit(MaximumBodyBytes)]
    [EnableRateLimiting(RateLimitingConfiguration.AnonymousAddressPolicy)]
    [ProducesResponseType<DataOutput<RegisterCommandOutput>>(StatusCodes.Status201Created)]
    [ProducesResponseType<DataOutput<RegisterCommandOutput>>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<DataOutput<RegisterCommandOutput>>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<DataOutput<RegisterCommandOutput>>(StatusCodes.Status503ServiceUnavailable)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status413PayloadTooLarge)]
    public Task<IActionResult> Register([FromBody] RegisterCommand? command) =>
        ExecuteAsync<RegisterCommand, RegisterCommandOutput>(command);

    /// <summary>
    ///     <c>POST /api/auth/login</c> (UC-02 steps 2–3, FR-AC-03, FR-AC-08, FR-AC-09): signs the device in with an
    ///     email and a password; 200 with its device session, or with a two-factor challenge (AF-01). With
    ///     <c>owner: true</c> it is the server's owner's sign-in (UC-77): relayed to Heimdall without a scope, and only a
    ///     Scope Admin of Mosaic's scope is signed in; a User's refused sign-in is never retried as the owner's.
    /// </summary>
    [HttpPost]
    [Route("login")]
    [AllowAnonymous]
    [RequestSizeLimit(MaximumBodyBytes)]
    [EnableRateLimiting(RateLimitingConfiguration.AnonymousAddressPolicy)]
    [ProducesResponseType<DataOutput<SignInCommandOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<SignInCommandOutput>>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<DataOutput<SignInCommandOutput>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<DataOutput<SignInCommandOutput>>(StatusCodes.Status503ServiceUnavailable)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status413PayloadTooLarge)]
    public Task<IActionResult> SignIn([FromBody] SignInCommand? command) =>
        ExecuteAsync<SignInCommand, SignInCommandOutput>(command);

    /// <summary>
    ///     <c>POST /api/auth/google</c> (UC-03 steps 2–4, FR-AC-05, FR-AC-08, FR-AC-09): signs the device in with a
    ///     Google ID token, registering the identity on its first sign-in with the invitation code; 200 with its device
    ///     session. 400 with <c>owner: true</c>: the server's owner signs in with a password.
    /// </summary>
    [HttpPost]
    [Route("google")]
    [AllowAnonymous]
    [RequestSizeLimit(MaximumBodyBytes)]
    [EnableRateLimiting(RateLimitingConfiguration.AnonymousAddressPolicy)]
    [ProducesResponseType<DataOutput<SignInCommandOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<SignInCommandOutput>>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<DataOutput<SignInCommandOutput>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<SignInCommandOutput>>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<DataOutput<SignInCommandOutput>>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<DataOutput<SignInCommandOutput>>(StatusCodes.Status503ServiceUnavailable)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status413PayloadTooLarge)]
    public Task<IActionResult> GoogleSignIn([FromBody] GoogleSignInCommand? command) =>
        ExecuteAsync<GoogleSignInCommand, SignInCommandOutput>(command);

    /// <summary>
    ///     <c>POST /api/auth/2fa/verify</c> (UC-02 AF-01, FR-AC-04, FR-AC-09): answers a sign-in's challenge with a
    ///     code or a recovery code; 200 with the device session. With <c>owner: true</c>, the owner's sign-in's
    ///     challenge, as on <c>login</c>.
    /// </summary>
    [HttpPost]
    [Route("2fa/verify")]
    [AllowAnonymous]
    [RequestSizeLimit(MaximumBodyBytes)]
    [EnableRateLimiting(RateLimitingConfiguration.AnonymousAddressPolicy)]
    [ProducesResponseType<DataOutput<SignInCommandOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<SignInCommandOutput>>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<DataOutput<SignInCommandOutput>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<DataOutput<SignInCommandOutput>>(StatusCodes.Status503ServiceUnavailable)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status413PayloadTooLarge)]
    public Task<IActionResult> VerifyTwoFactor([FromBody] VerifyTwoFactorCommand? command) =>
        ExecuteAsync<VerifyTwoFactorCommand, SignInCommandOutput>(command);

    /// <summary>
    ///     <c>POST /api/auth/2fa/challenge/resend</c> (UC-02 AF-01, FR-AC-04): asks for a new email code for a
    ///     sign-in's challenge; 200 alike whether or not one went out.
    /// </summary>
    [HttpPost]
    [Route("2fa/challenge/resend")]
    [AllowAnonymous]
    [RequestSizeLimit(MaximumBodyBytes)]
    [EnableRateLimiting(RateLimitingConfiguration.AnonymousAddressPolicy)]
    [ProducesResponseType<DataOutput<ResendTwoFactorCodeCommandOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<ResendTwoFactorCodeCommandOutput>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<DataOutput<ResendTwoFactorCodeCommandOutput>>(StatusCodes.Status503ServiceUnavailable)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status413PayloadTooLarge)]
    public Task<IActionResult> ResendTwoFactorCode([FromBody] ResendTwoFactorCodeCommand? command) =>
        ExecuteAsync<ResendTwoFactorCodeCommand, ResendTwoFactorCodeCommandOutput>(command);

    /// <summary>
    ///     <c>POST /api/auth/password-recovery</c> (UC-04 steps 1–3, FR-AC-06): asks Heimdall to email a link to reset
    ///     the password; 200 alike whether or not the address belongs to anyone. With <c>owner: true</c> the request
    ///     names Mosaic's scope with <c>scopeAdmin: true</c> (Heimdall FR-PR-09), and Heimdall emails the server's owner
    ///     a link to the same reset page as a User's (UC-77).
    /// </summary>
    [HttpPost]
    [Route("password-recovery")]
    [AllowAnonymous]
    [RequestSizeLimit(MaximumBodyBytes)]
    [EnableRateLimiting(RateLimitingConfiguration.AnonymousAddressPolicy)]
    [ProducesResponseType<DataOutput<PasswordRecoveryCommandOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<PasswordRecoveryCommandOutput>>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<DataOutput<PasswordRecoveryCommandOutput>>(StatusCodes.Status503ServiceUnavailable)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status413PayloadTooLarge)]
    public Task<IActionResult> PasswordRecovery([FromBody] PasswordRecoveryCommand? command) =>
        ExecuteAsync<PasswordRecoveryCommand, PasswordRecoveryCommandOutput>(command);

    /// <summary>
    ///     <c>POST /api/auth/password-reset</c> (UC-04 step 4, FR-AC-06): sets a new password with the token of the
    ///     emailed link; 200 saying the vault passphrase did not change, or 400 when the link no longer works (AF-01) or
    ///     the password does not meet Heimdall's rules (AF-02).
    /// </summary>
    [HttpPost]
    [Route("password-reset")]
    [AllowAnonymous]
    [RequestSizeLimit(MaximumBodyBytes)]
    [EnableRateLimiting(RateLimitingConfiguration.AnonymousAddressPolicy)]
    [ProducesResponseType<DataOutput<ResetPasswordCommandOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<ResetPasswordCommandOutput>>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<DataOutput<ResetPasswordCommandOutput>>(StatusCodes.Status503ServiceUnavailable)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status413PayloadTooLarge)]
    public Task<IActionResult> ResetPassword([FromBody] ResetPasswordCommand? command) =>
        ExecuteAsync<ResetPasswordCommand, ResetPasswordCommandOutput>(command);

    /// <summary>
    ///     Runs an identity command, not with the request's token: once Heimdall has signed the identity in, the
    ///     account and the device are created, or not, as one unit.
    /// </summary>
    private async Task<IActionResult> ExecuteAsync<TCommand, TOutput>(TCommand? command)
        where TCommand : ArturRios.Mediator.Command.BaseCommand, new()
        where TOutput : ArturRios.Mediator.Command.CommandOutput
    {
        if (Request.ContentLength > MaximumBodyBytes)
        {
            return TooLarge();
        }

        var output = await commands.ExecuteCommandAsync<TCommand, TOutput>(command ?? new TCommand(),
            CancellationToken.None);

        return Answer(output);
    }

    private ObjectResult TooLarge() =>
        StatusCode(StatusCodes.Status413PayloadTooLarge, DataOutput<object?>.New.WithError(BodyTooLarge));

    private IActionResult Answer<T>(DataOutput<T?> output)
    {
        if (output is IRateLimitedOutput limited)
        {
            Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(limited.RetryAfter.TotalSeconds))
                .ToString(CultureInfo.InvariantCulture);
        }

        return output.ToActionResult(statusMap: IdentityMessageMap.Statuses).Result!;
    }
}
