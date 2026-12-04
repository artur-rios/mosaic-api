using ArturRios.Mediator.Command;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.WebApi.Security;
using ArturRios.Output;
using ArturRios.Util.WebApi.AspNetCore;
using ArturRios.Util.WebApi.Security.Extensions;
using Microsoft.AspNetCore.Mvc;

namespace ArturRios.Mosaic.WebApi.Controllers;

/// <summary>
///     The vault endpoints (System Requirements Document §5.3): creating the calling device's vault (UC-09). Reading the
///     envelopes (UC-10) and replacing them (UC-12, UC-13, UC-59) join it with their use cases.
/// </summary>
/// <remarks>
///     The account is the one the device's access token names: the request carries nothing else that names one, so a
///     device only ever creates its own account's vault. The bodies hold envelopes and wrapped keys, which are never
///     logged (NFR-10).
/// </remarks>
[Route("api/vault")]
public class VaultController(CommandMediator commands) : Controller
{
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
