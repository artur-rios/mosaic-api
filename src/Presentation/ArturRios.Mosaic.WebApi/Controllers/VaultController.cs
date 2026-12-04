using ArturRios.Mediator.Command;
using ArturRios.Mediator.Query;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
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
///     The vault endpoints (System Requirements Document §5.3): creating the calling device's vault (UC-09) and reading
///     its envelopes to unlock it (UC-10). Replacing them (UC-12, UC-13, UC-59) joins it with its use cases.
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
    ///     token; 403 for an agent device, which never receives the vault key; 404 when the account has no vault yet.
    /// </summary>
    [HttpGet]
    [Route("")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<VaultQueryOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<VaultQueryOutput>>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<DataOutput<VaultQueryOutput>>(StatusCodes.Status404NotFound)]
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

    /// <summary>
    ///     <c>POST /api/vault</c> (UC-09 step 4, FR-VK-01 to FR-VK-04, FR-VK-15): stores the calling device's account's
    ///     passphrase and recovery envelopes and its first content keys, given in the body as
    ///     <c>{ passphraseEnvelope, recoveryEnvelope, contentKeys }</c>, each envelope
    ///     <c>{ wrappedKey, salt, opsLimit, memLimit }</c> and each content key <c>{ id, wrappedKey }</c>, bytes in base64.
    ///     201 when they are stored; 400 when a key is missing or not one Mosaic makes; 401 without a valid access token;
    ///     403 for an agent device; 409 when the account already has a vault, created meanwhile by another device
    ///     included (AF-03); 413 for a body over <see cref="MaximumBodyBytes" />; 503 when they cannot be stored now.
    /// </summary>
    [HttpPost]
    [Route("")]
    [RequestSizeLimit(MaximumBodyBytes)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<CreateVaultCommandOutput>>(StatusCodes.Status201Created)]
    [ProducesResponseType<DataOutput<CreateVaultCommandOutput>>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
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
}
