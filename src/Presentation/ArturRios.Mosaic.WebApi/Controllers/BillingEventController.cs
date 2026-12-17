using System.Text;
using ArturRios.Mediator.Command;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Infrastructure.Billing;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.WebApi.RateLimiting;
using ArturRios.Output;
using ArturRios.Util.WebApi.AspNetCore;
using ArturRios.Util.WebApi.Security.Attributes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ArturRios.Mosaic.WebApi.Controllers;

/// <summary>
///     <c>POST /api/billing/events</c>: where the payment provider delivers its events (IR-23, UC-75). Anonymous, since
///     the provider has no account here: its signature headers (<c>webhook-id</c>, <c>webhook-timestamp</c>,
///     <c>webhook-signature</c>) are what authenticate it, and nothing is done with an event until the signature and its
///     timestamp check out.
/// </summary>
/// <remarks>
///     <para>
///         With payments off (<c>MOSAIC_PAYMENTS_ENABLED</c> unset or <c>false</c>, as on every self-hosted server) the
///         endpoint does not exist: 404, whatever is sent.
///     </para>
///     <para>
///         The body is read as sent, never bound to a model: the signature covers it exactly. Neither it nor the headers
///         are ever logged. A body over <see cref="MaximumBodyBytes" /> is refused with 413 without being read further;
///         the provider's events are a few kilobytes.
///     </para>
///     <para>
///         200 for an event recorded, one recorded already, and one the server does not take up (another app's, or no
///         subscription's); 401 for a signature or timestamp that does not verify; 400 for a signed body that cannot be
///         read; 503 when it cannot be recorded now, which the provider sends again.
///     </para>
/// </remarks>
[Route("api/billing/events")]
public class BillingEventController(CommandMediator commands, PaymentsOptions payments) : Controller
{
    public const int MaximumBodyBytes = 1024 * 1024;

    public const string BodyTooLarge = "The event is too large.";

    [HttpPost]
    [Route("")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitingConfiguration.BillingEventsPolicy)]
    [ProducesResponseType<DataOutput<RecordBillingEventCommandOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<RecordBillingEventCommandOutput>>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<DataOutput<RecordBillingEventCommandOutput>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType<DataOutput<RecordBillingEventCommandOutput>>(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<DataOutput<RecordBillingEventCommandOutput>>(StatusCodes.Status503ServiceUnavailable)]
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
                DataOutput<RecordBillingEventCommandOutput?>.New.WithError(BodyTooLarge));
        }

        var command = new RecordBillingEventCommand
        {
            Headers = Request.Headers.ToDictionary(header => header.Key, header => header.Value.ToString(),
                StringComparer.OrdinalIgnoreCase),
            RawBody = Encoding.UTF8.GetString(body)
        };

        // Not the request's token: an event that has begun to be recorded is recorded or not, never half.
        var output = await commands.ExecuteCommandAsync<RecordBillingEventCommand, RecordBillingEventCommandOutput>(
            command, CancellationToken.None);

        return output.ToActionResult(statusMap: BillingEventMessageMap.Statuses).Result!;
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
