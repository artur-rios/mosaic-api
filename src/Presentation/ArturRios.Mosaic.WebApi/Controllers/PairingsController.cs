using System.Globalization;
using ArturRios.Mediator.Command;
using ArturRios.Mediator.Query;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Mosaic.WebApi.Filters;
using ArturRios.Mosaic.WebApi.RateLimiting;
using ArturRios.Mosaic.WebApi.Security;
using ArturRios.Output;
using ArturRios.Util.WebApi.AspNetCore;
using ArturRios.Util.WebApi.Security.Attributes;
using ArturRios.Util.WebApi.Security.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ArturRios.Mosaic.WebApi.Controllers;

/// <summary>
///     The pairing endpoints (System Requirements Document §5.3, UC-11, FR-VK-09, FR-VK-10): an unlocked full device opens
///     a pairing, reads the request and approves it with the keys sealed to the new device; the new device, which has no
///     session yet, requests it with the code or the QR code's secret and claims its keys and its device session.
/// </summary>
/// <remarks>
///     <para>
///         Requesting and claiming are anonymous and limited per address (NFR-08): requests share the sign-ins' budget,
///         claims, which a new device repeats while the User decides, have their own (<c>MOSAIC_RATE_LIMIT_PAIRING_*</c>)
///         and each pairing's (<c>MOSAIC_RATE_LIMIT_CLAIM_*</c>). A 429 says how long to wait in <c>Retry-After</c>.
///     </para>
///     <para>
///         The answers hold secrets, codes, tokens and sealed keys: none is logged nor stored by a cache (NFR-10). A body
///         declared over its limit is refused with 413 before it is read.
///     </para>
/// </remarks>
[Route("api/pairings")]
public class PairingsController(QueryMediator queries, CommandMediator commands) : Controller
{
    /// <summary>The largest body of a request, a claim or an opening: a device with its keys, or a list of identifiers.</summary>
    public const int MaximumBodyBytes = 64 * 1024;

    /// <summary>The largest approval: a sealed key for each of an agent device's projects, at most 1000 of them.</summary>
    public const int MaximumApprovalBytes = 1024 * 1024;

    /// <summary>
    ///     <c>POST /api/pairings</c> (UC-11 steps 1–2): <c>{ deviceKind, contentKeyIds }</c>, <c>Full</c> without projects or
    ///     <c>Agent</c> with its projects' content key identifiers; 201 with <c>{ pairingId, secret, code, deviceKind,
    ///     contentKeyIds, expiresAt }</c>, shown this once. 403 from an agent device; 404 without a vault.
    /// </summary>
    [RefusedOnceMoved]
    [HttpPost]
    [Route("")]
    [RequestSizeLimit(MaximumBodyBytes)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<OpenPairingCommandOutput>>(StatusCodes.Status201Created)]
    [ProducesResponseType<DataOutput<OpenPairingCommandOutput>>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<OpenPairingCommandOutput>>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<DataOutput<OpenPairingCommandOutput>>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status413PayloadTooLarge)]
    public async Task<IActionResult> Open([FromBody] OpenPairingCommand? command)
    {
        if (Request.ContentLength > MaximumBodyBytes)
        {
            return TooLarge();
        }

        var device = HttpContext.GetUser<DeviceSessionUser>()!;
        command ??= new OpenPairingCommand();
        command.AccountId = device.AccountId;
        command.DeviceId = device.DeviceId;
        command.CallerKind = device.Kind;

        var output = await commands.ExecuteCommandAsync<OpenPairingCommand, OpenPairingCommandOutput>(command,
            CancellationToken.None);

        return Answer(output);
    }

    /// <summary>
    ///     <c>PUT /api/pairings/request</c> (UC-11 step 3), anonymous: <c>{ code }</c> or <c>{ pairingId, secret }</c>, and
    ///     <c>device</c> as a sign-in describes it; 200 with <c>{ pairingId, claimToken, deviceKind, expiresAt }</c>. 404 for
    ///     a code or secret that names no pairing (AF-02), 410 for an expired or closed one (AF-01), 409 for one another
    ///     device already requested (AF-04).
    /// </summary>
    [HttpPut]
    [Route("request")]
    [AllowAnonymous]
    [RequestSizeLimit(MaximumBodyBytes)]
    [EnableRateLimiting(RateLimitingConfiguration.AnonymousAddressPolicy)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<RequestPairingCommandOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<RequestPairingCommandOutput>>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<DataOutput<RequestPairingCommandOutput>>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<DataOutput<RequestPairingCommandOutput>>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<DataOutput<RequestPairingCommandOutput>>(StatusCodes.Status410Gone)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> RequestPairing([FromBody] RequestPairingCommand? command)
    {
        if (Request.ContentLength > MaximumBodyBytes)
        {
            return TooLarge();
        }

        var output = await commands.ExecuteCommandAsync<RequestPairingCommand, RequestPairingCommandOutput>(
            command ?? new RequestPairingCommand(), CancellationToken.None);

        return Answer(output);
    }

    /// <summary>
    ///     <c>GET /api/pairings/{id}</c> (UC-11 step 4): the pairing as the device that opened it sees it, with the
    ///     requesting device's name, platform, client and public keys once one asked. 404 to any other device.
    /// </summary>
    [HttpGet]
    [Route("{id:guid}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<PairingQueryOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<PairingQueryOutput>>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<DataOutput<PairingQueryOutput>>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid id)
    {
        var device = HttpContext.GetUser<DeviceSessionUser>()!;

        var output = await queries.ExecuteQueryAsync<GetPairingQuery, PairingQueryOutput>(
            new GetPairingQuery
            {
                AccountId = device.AccountId,
                DeviceId = device.DeviceId,
                CallerKind = device.Kind,
                PairingId = id
            },
            HttpContext.RequestAborted);

        return output.ToActionResult(statusMap: PairingMessageMap.Statuses).Result!;
    }

    /// <summary>
    ///     <c>PUT /api/pairings/{id}/approval</c> (UC-11 step 5, AF-03): <c>{ approved: true, sealedKeys }</c>, each
    ///     <c>{ contentKeyId, sealedKey }</c> (no identifier for the vault key), or <c>{ approved: false }</c> to decline;
    ///     200 with the pairing's status. 409 once it is finished or before a device asked.
    /// </summary>
    [HttpPut]
    [Route("{id:guid}/approval")]
    [RequestSizeLimit(MaximumApprovalBytes)]
    [ProducesResponseType<DataOutput<ApprovePairingCommandOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<ApprovePairingCommandOutput>>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<ApprovePairingCommandOutput>>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<DataOutput<ApprovePairingCommandOutput>>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<DataOutput<ApprovePairingCommandOutput>>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status413PayloadTooLarge)]
    public async Task<IActionResult> Approve(Guid id, [FromBody] ApprovePairingCommand? command)
    {
        if (Request.ContentLength > MaximumApprovalBytes)
        {
            return TooLarge();
        }

        var device = HttpContext.GetUser<DeviceSessionUser>()!;
        command ??= new ApprovePairingCommand();
        command.AccountId = device.AccountId;
        command.DeviceId = device.DeviceId;
        command.CallerKind = device.Kind;
        command.PairingId = id;

        var output = await commands.ExecuteCommandAsync<ApprovePairingCommand, ApprovePairingCommandOutput>(command,
            CancellationToken.None);

        return Answer(output);
    }

    /// <summary>
    ///     <c>POST /api/pairings/claim</c> (UC-11 step 6, FR-AC-09), anonymous: <c>{ pairingId, claimToken }</c>. 202 while
    ///     the User decides; 200 once approved, with the new device's session, kind and <c>sealedKeys</c>; 410 when declined
    ///     (AF-03) or expired (AF-01); 404 for a pairing and token that match none, or one already claimed.
    /// </summary>
    [HttpPost]
    [Route("claim")]
    [AllowAnonymous]
    [RequestSizeLimit(MaximumBodyBytes)]
    [EnableRateLimiting(RateLimitingConfiguration.PairingClaimAddressPolicy)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<ClaimPairingCommandOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<ClaimPairingCommandOutput>>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<DataOutput<ClaimPairingCommandOutput>>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<DataOutput<ClaimPairingCommandOutput>>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<DataOutput<ClaimPairingCommandOutput>>(StatusCodes.Status410Gone)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Claim([FromBody] ClaimPairingCommand? command)
    {
        if (Request.ContentLength > MaximumBodyBytes)
        {
            return TooLarge();
        }

        var output = await commands.ExecuteCommandAsync<ClaimPairingCommand, ClaimPairingCommandOutput>(
            command ?? new ClaimPairingCommand(), CancellationToken.None);

        return Answer(output);
    }

    private ObjectResult TooLarge() =>
        StatusCode(StatusCodes.Status413PayloadTooLarge, DataOutput<object?>.New.WithError(AuthController.BodyTooLarge));

    private IActionResult Answer<T>(DataOutput<T?> output)
    {
        if (output is IRateLimitedOutput limited)
        {
            Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(limited.RetryAfter.TotalSeconds))
                .ToString(CultureInfo.InvariantCulture);
        }

        return output.ToActionResult(statusMap: PairingMessageMap.Statuses).Result!;
    }
}
