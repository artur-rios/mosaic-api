using ArturRios.Mediator.Command;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Infrastructure.Paddle;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.WebApi.RateLimiting;
using ArturRios.Output;
using ArturRios.Util.WebApi.AspNetCore;
using ArturRios.Util.WebApi.Security.Attributes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ArturRios.Mosaic.WebApi.Controllers;

/// <summary>
///     <c>POST /api/paddle/notifications</c>: where Paddle delivers its notifications (IR-23, UC-75). Anonymous,
///     since Paddle has no account here: its <c>Paddle-Signature</c> is what authenticates it, and nothing is
///     done with a notification until the signature and its timestamp check out.
/// </summary>
/// <remarks>
///     <para>
///         With payments off (<c>MOSAIC_PAYMENTS_ENABLED</c> unset or <c>false</c>, as on every self-hosted
///         server) the endpoint does not exist: 404, whatever is sent.
///     </para>
///     <para>
///         The body is read as raw bytes, never bound to a model: the signature covers the bytes exactly as
///         sent. It is never logged. A body over <see cref="MaximumBodyBytes" /> is refused with 413 without
///         being read further; Paddle's notifications are a few kilobytes.
///     </para>
/// </remarks>
[Route("api/paddle/notifications")]
public class PaddleNotificationController(CommandMediator commands, PaymentsOptions payments) : Controller
{
    public const string SignatureHeader = "Paddle-Signature";

    public const int MaximumBodyBytes = 1024 * 1024;

    public const string BodyTooLarge = "The notification is too large.";

    [HttpPost]
    [Route("")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitingConfiguration.PaddleNotificationsPolicy)]
    [ProducesResponseType<DataOutput<RecordPaddleNotificationCommandOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<RecordPaddleNotificationCommandOutput>>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<DataOutput<RecordPaddleNotificationCommandOutput>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType<DataOutput<RecordPaddleNotificationCommandOutput>>(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Receive()
    {
        if (!payments.Enabled)
        {
            return NotFound();
        }

        var body = await ReadBodyAsync(HttpContext.RequestAborted);

        if (body is null)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge,
                DataOutput<RecordPaddleNotificationCommandOutput?>.New.WithError(BodyTooLarge));
        }

        var command = new RecordPaddleNotificationCommand
        {
            RawBody = body,
            Signature = Request.Headers[SignatureHeader].FirstOrDefault()
        };

        // Not the request's token: a notification that has begun to be recorded is recorded or not, never half.
        var output = await commands.ExecuteCommandAsync<RecordPaddleNotificationCommand, RecordPaddleNotificationCommandOutput>(
            command, CancellationToken.None);

        return output.ToActionResult(statusMap: PaddleNotificationMessageMap.Statuses).Result!;
    }

    private async Task<byte[]?> ReadBodyAsync(CancellationToken cancellationToken)
    {
        if (Request.ContentLength > MaximumBodyBytes)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;

        while ((read = await Request.Body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaximumBodyBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }
}
