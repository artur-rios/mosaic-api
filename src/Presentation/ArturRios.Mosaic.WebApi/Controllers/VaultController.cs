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
using ArturRios.Mosaic.WebApi.Security;
using ArturRios.Output;
using ArturRios.Util.WebApi.AspNetCore;
using ArturRios.Util.WebApi.Security.Extensions;
using Microsoft.AspNetCore.Mvc;

namespace ArturRios.Mosaic.WebApi.Controllers;

/// <summary>
///     The vault endpoints (System Requirements Document §5.3): creating the calling device's vault (UC-09), reading its
///     envelopes to unlock it (UC-10), replacing its passphrase envelope (UC-12), and replacing its vault key, both envelopes
///     with it, after a full device was removed (UC-59).
/// </summary>
/// <remarks>
///     The account is the one the device's access token names: the request carries nothing else that names one, so a
///     device only ever creates and reads its own account's vault. The bodies and answers hold envelopes and wrapped
///     keys, which are never logged nor stored by a cache (NFR-10).
/// </remarks>
[Route("api/vault")]
public class VaultController(CommandMediator commands, QueryMediator queries) : Controller
{
    /// <summary>
    ///     <c>GET /api/vault</c> (UC-10 step 2, FR-VK-07): the calling device's account's envelopes,
    ///     <c>{ passphraseEnvelope, recoveryEnvelope }</c>, each <c>{ wrappedKey, salt, opsLimit, memLimit }</c> with bytes in
    ///     base64, as the device that created the vault sent them; the device opens them itself. 401 without a valid access
    ///     token; 403 for an agent device, which never receives the vault key; 404 when the account has no vault yet; 410
    ///     with <c>vaultDeletedAt</c> when the server deleted it after its subscription ended (UC-76), until a device
    ///     uploads it again.
    /// </summary>
    [HttpGet]
    [Route("")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<VaultQueryOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<VaultQueryOutput>>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<DataOutput<VaultQueryOutput>>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<DataOutput<VaultQueryOutput>>(StatusCodes.Status410Gone)]
    public async Task<IActionResult> Get()
    {
        var device = HttpContext.GetUser<DeviceSessionUser>()!;

        var output = await queries.ExecuteQueryAsync<GetVaultQuery, VaultQueryOutput>(
            new GetVaultQuery { AccountId = device.AccountId, DeviceKind = device.Kind }, HttpContext.RequestAborted);

        return output.ToActionResult(statusMap: VaultMessageMap.Statuses).Result!;
    }

    /// <summary>
    ///     The largest body a vault's creation takes: two envelopes and <see cref="Domain.Vault.NewVault.MaximumContentKeys" />
    ///     content keys, with room to spare.
    /// </summary>
    public const int MaximumBodyBytes = 256 * 1024;

    /// <summary>The largest body a passphrase change takes: one envelope and one wrapped key, with room to spare.</summary>
    public const int MaximumPassphraseBodyBytes = 16 * 1024;

    /// <summary>
    ///     <c>POST /api/vault</c> (UC-09 step 4, FR-VK-01 to FR-VK-04, FR-VK-15): stores the calling device's account's
    ///     passphrase and recovery envelopes and its first content keys, given in the body as
    ///     <c>{ passphraseEnvelope, recoveryEnvelope, contentKeys }</c>, each envelope
    ///     <c>{ wrappedKey, salt, opsLimit, memLimit }</c> and each content key <c>{ id, wrappedKey }</c>, bytes in base64.
    ///     201 when they are stored; 400 when a key is missing or not one Mosaic makes; 401 without a valid access token;
    ///     403 for an agent device; 409 when the account already has a vault, created meanwhile by another device
    ///     included (AF-03); 413 for a body over <see cref="MaximumBodyBytes" />; 503 when they cannot be stored now. A vault
    ///     the server deleted after its subscription ended (UC-76) is uploaded again the same way, with the
    ///     <c>vaultKeyVersion</c> the device holds, once a subscription accepts uploads: 402 before.
    /// </summary>
    [HttpPost]
    [Route("")]
    [RequestSizeLimit(MaximumBodyBytes)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<CreateVaultCommandOutput>>(StatusCodes.Status201Created)]
    [ProducesResponseType<DataOutput<CreateVaultCommandOutput>>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<CreateVaultCommandOutput>>(StatusCodes.Status402PaymentRequired)]
    [ProducesResponseType<DataOutput<CreateVaultCommandOutput>>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<DataOutput<CreateVaultCommandOutput>>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<DataOutput<CreateVaultCommandOutput>>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType<DataOutput<CreateVaultCommandOutput>>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Create([FromBody] CreateVaultCommand? command)
    {
        if (Request.ContentLength > MaximumBodyBytes)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge,
                DataOutput<object?>.New.WithError(AuthController.BodyTooLarge));
        }

        var device = HttpContext.GetUser<DeviceSessionUser>()!;
        command ??= new CreateVaultCommand();
        command.AccountId = device.AccountId;
        command.DeviceKind = device.Kind;

        // Not with the request's token: a creation that has begun stores everything or nothing, even if the device stops
        // waiting.
        var output = await commands.ExecuteCommandAsync<CreateVaultCommand, CreateVaultCommandOutput>(command,
            CancellationToken.None);

        return output.ToActionResult(statusMap: VaultMessageMap.Statuses).Result!;
    }

    /// <summary>
    ///     <c>PUT /api/vault/passphrase-envelope</c> (UC-12 step 4, FR-VK-11): replaces the calling device's account's
    ///     passphrase envelope with <c>passphraseEnvelope</c> (<c>{ wrappedKey, salt, opsLimit, memLimit }</c>, bytes in
    ///     base64), which the device wrapped with the new passphrase, if the account's envelope still holds
    ///     <c>replacedWrappedKey</c>, the wrapped key of the envelope the device read and opened with the current
    ///     passphrase. The recovery envelope and the content keys are not touched. 200 when it is replaced; 400 when either
    ///     is missing or not one Mosaic makes; 401 without a valid access token; 403 for an agent device; 404 when the
    ///     account has no vault; 409 when the envelope was replaced since the device read it, by another device included:
    ///     nothing changes, and the device asks for the passphrase now current; 413 for a body over
    ///     <see cref="MaximumPassphraseBodyBytes" />; 429 with <c>Retry-After</c> for too many changes of the account;
    ///     503 when it cannot be saved now.
    /// </summary>
    [RefusedOnceMoved]
    [HttpPut]
    [Route("passphrase-envelope")]
    [RequestSizeLimit(MaximumPassphraseBodyBytes)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<ReplacePassphraseEnvelopeCommandOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<ReplacePassphraseEnvelopeCommandOutput>>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<ReplacePassphraseEnvelopeCommandOutput>>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<DataOutput<ReplacePassphraseEnvelopeCommandOutput>>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<DataOutput<ReplacePassphraseEnvelopeCommandOutput>>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType<DataOutput<ReplacePassphraseEnvelopeCommandOutput>>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<DataOutput<ReplacePassphraseEnvelopeCommandOutput>>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> ReplacePassphraseEnvelope([FromBody] ReplacePassphraseEnvelopeCommand? command)
    {
        if (Request.ContentLength > MaximumPassphraseBodyBytes)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge,
                DataOutput<object?>.New.WithError(AuthController.BodyTooLarge));
        }

        var device = HttpContext.GetUser<DeviceSessionUser>()!;
        command ??= new ReplacePassphraseEnvelopeCommand();
        command.AccountId = device.AccountId;
        command.DeviceKind = device.Kind;

        // Not with the request's token: a replacement that has begun is saved or refused, even if the device stops waiting.
        var output = await commands
            .ExecuteCommandAsync<ReplacePassphraseEnvelopeCommand, ReplacePassphraseEnvelopeCommandOutput>(command,
                CancellationToken.None);

        if (output is IRateLimitedOutput limited)
        {
            Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(limited.RetryAfter.TotalSeconds))
                .ToString(CultureInfo.InvariantCulture);
        }

        return output.ToActionResult(statusMap: VaultMessageMap.Statuses).Result!;
    }

    /// <summary>The largest body a vault key's replacement takes: every content key twice wrapped, and the sealed keys.</summary>
    public const int MaximumReplacementBodyBytes = 2 * 1024 * 1024;

    /// <summary>
    ///     <c>PUT /api/vault/envelopes</c> (UC-59 steps 2–3, FR-VK-19, FR-VK-20): replaces the vault key after a full device
    ///     was removed, in one operation: <c>{ vaultKeyVersion, passphraseEnvelope, recoveryEnvelope, contentKeys,
    ///     sealedKeys }</c>, the version replaced, both envelopes around the new vault key, every content key the vault keeps
    ///     wrapped again by it, <c>{ id, kind, wrappedKey }</c>, with a successor <c>{ id, kind, wrappedKey, replaces }</c>
    ///     for each key due, and the keys sealed to the remaining devices, <c>{ deviceId, contentKeyId, sealedKey }</c>: the
    ///     new vault key to every full device, each successor to the agent devices that held the key it replaces. The
    ///     calling device must hold the replacement's claim. 200 with <c>{ vaultKeyVersion }</c>, and the account's devices
    ///     are told <c>KeysChanged</c>; 200 again for a try already stored; 400 when it is not one Mosaic makes; 401
    ///     without a valid access token; 403 for an agent device; 404 when the account has no vault; 409 when the device
    ///     does not hold the claim, the vault key is not due, the version changed, or the keys or devices changed since the
    ///     device read them; 413 for a body over <see cref="MaximumReplacementBodyBytes" />; 503 when it cannot be stored
    ///     now. Nothing changes unless it is stored whole.
    /// </summary>
    [RefusedOnceMoved]
    [HttpPut]
    [Route("envelopes")]
    [RequestSizeLimit(MaximumReplacementBodyBytes)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<ReplaceVaultKeyCommandOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<ReplaceVaultKeyCommandOutput>>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<ReplaceVaultKeyCommandOutput>>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<DataOutput<ReplaceVaultKeyCommandOutput>>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<DataOutput<ReplaceVaultKeyCommandOutput>>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType<DataOutput<ReplaceVaultKeyCommandOutput>>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> ReplaceVaultKey([FromBody] ReplaceVaultKeyCommand? command)
    {
        if (Request.ContentLength > MaximumReplacementBodyBytes)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge,
                DataOutput<object?>.New.WithError(AuthController.BodyTooLarge));
        }

        var device = HttpContext.GetUser<DeviceSessionUser>()!;
        command ??= new ReplaceVaultKeyCommand();
        command.AccountId = device.AccountId;
        command.DeviceId = device.DeviceId;
        command.DeviceKind = device.Kind;

        // Not with the request's token: a replacement that has begun is stored or refused as one unit.
        var output = await commands.ExecuteCommandAsync<ReplaceVaultKeyCommand, ReplaceVaultKeyCommandOutput>(command,
            CancellationToken.None);

        return output.ToActionResult(statusMap: VaultMessageMap.Statuses).Result!;
    }

    /// <summary>The largest body of a move's record: a kind and an address of at most 2048 characters.</summary>
    public const int MaximumMoveBodyBytes = 8 * 1024;

    /// <summary>
    ///     <c>PUT /api/vault/move</c> (UC-55 step 4, FR-RM-05): records that the calling device moved its account's vault to
    ///     another remote, <c>{ kind, address }</c>: <c>Server</c> with its http or https address, or <c>Device</c>,
    ///     <c>Folder</c>, <c>Dropbox</c> or <c>OneDrive</c>. 200 with <c>{ moved: { kind, address, movedAt, deviceId,
    ///     deviceName } }</c>, and the same again for the same move; 400 for a target the server does not record; 401
    ///     without a valid access token; 403 for an agent device; 404 when the account has no vault; 409 with the move that
    ///     stands when another was recorded; 413 for a body over <see cref="MaximumMoveBodyBytes" />; 503 when it cannot be
    ///     recorded now. It is recorded whatever the account's subscription (AF-04), and the account's devices are told
    ///     live (<c>VaultMoved</c>). Nothing of the vault is deleted.
    /// </summary>
    [HttpPut]
    [Route("move")]
    [RequestSizeLimit(MaximumMoveBodyBytes)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<RecordVaultMoveCommandOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<RecordVaultMoveCommandOutput>>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<RecordVaultMoveCommandOutput>>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<DataOutput<RecordVaultMoveCommandOutput>>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<DataOutput<RecordVaultMoveCommandOutput>>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType<DataOutput<RecordVaultMoveCommandOutput>>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> RecordMove([FromBody] RecordVaultMoveCommand? command)
    {
        if (Request.ContentLength > MaximumMoveBodyBytes)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge,
                DataOutput<object?>.New.WithError(AuthController.BodyTooLarge));
        }

        var device = HttpContext.GetUser<DeviceSessionUser>()!;
        command ??= new RecordVaultMoveCommand();
        command.AccountId = device.AccountId;
        command.DeviceId = device.DeviceId;
        command.DeviceKind = device.Kind;

        // Not with the request's token: a move being recorded is recorded, even if the device stops waiting.
        var output = await commands.ExecuteCommandAsync<RecordVaultMoveCommand, RecordVaultMoveCommandOutput>(command,
            CancellationToken.None);

        return output.ToActionResult(statusMap: VaultMessageMap.Statuses).Result!;
    }

    /// <summary>
    ///     <c>GET /api/vault/move</c> (UC-55 step 5): where the calling device's account's vault was moved,
    ///     <c>{ moved: { kind, address, movedAt, deviceId, deviceName } }</c>; 404 while it was not. Every device of the
    ///     account may read it, an agent device included. 401 without a valid access token.
    /// </summary>
    [HttpGet]
    [Route("move")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<VaultMoveQueryOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<VaultMoveQueryOutput>>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetMove()
    {
        var device = HttpContext.GetUser<DeviceSessionUser>()!;

        var output = await queries.ExecuteQueryAsync<GetVaultMoveQuery, VaultMoveQueryOutput>(
            new GetVaultMoveQuery { AccountId = device.AccountId }, HttpContext.RequestAborted);

        return output.ToActionResult(statusMap: VaultMessageMap.Statuses).Result!;
    }
}
