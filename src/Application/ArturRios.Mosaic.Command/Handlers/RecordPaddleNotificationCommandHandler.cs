using System.Text.Json;
using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Mosaic.Shared.Payments;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     Receives a Paddle notification (IR-23): verifies its signature and timestamp before anything else, then
///     records it once. Applying it to the account's subscription is UC-75's.
/// </summary>
/// <remarks>
///     <para>
///         The order is the requirement. Nothing is read from an unverified body, so a forged notification
///         costs one HMAC and changes nothing (NFR-23). A repeated notification, which Paddle sends until it
///         sees a success, is answered with a success and recorded nothing again (UC-75 AF-02, NFR-22).
///     </para>
///     <para>
///         The body is never logged, nor are the identifiers read from it: the log says only what was refused
///         and why, in a fixed vocabulary (NFR-10).
///     </para>
/// </remarks>
public class RecordPaddleNotificationCommandHandler(
    IPaddleSignatureVerifier verifier,
    IAsyncRepository<PaddleNotification, long> notifications,
    TimeProvider clock,
    ILogger<RecordPaddleNotificationCommandHandler> logger)
    : ICommandHandlerAsync<RecordPaddleNotificationCommand, RecordPaddleNotificationCommandOutput>
{
    public async Task<DataOutput<RecordPaddleNotificationCommandOutput?>> HandleAsync(
        RecordPaddleNotificationCommand command, CancellationToken cancellationToken = default)
    {
        var check = verifier.Verify(command.Signature, command.RawBody);

        if (check != PaddleSignatureCheck.Valid)
        {
            logger.LogWarning("Refused a Paddle notification: its signature is {SignatureCheck}", check);
            MosaicMetrics.PaddleNotification("refused");

            return Failure(PaddleNotificationMessages.SignatureRejected);
        }

        if (!TryRead(command.RawBody, out var notification))
        {
            logger.LogWarning("Refused a signed Paddle notification whose body could not be read");
            MosaicMetrics.PaddleNotification("refused");

            return Failure(PaddleNotificationMessages.Malformed);
        }

        if (await notifications.Query().AnyAsync(x => x.NotificationId == notification.NotificationId, cancellationToken))
        {
            return Repeated();
        }

        notification.ProcessedAt = clock.GetUtcNow();

        var created = await notifications.CreateAsync(notification, cancellationToken);

        if (created.Success)
        {
            logger.LogInformation("Recorded a Paddle {EventType} notification", notification.EventType);
            MosaicMetrics.PaddleNotification("recorded");

            return Success(PaddleNotificationMessages.Recorded);
        }

        // Two deliveries of one notification racing each other: the other one recorded it first.
        if (created.Errors.Contains(RelationalErrors.UniqueViolationMessage))
        {
            return Repeated();
        }

        logger.LogError("Could not record a Paddle notification: {Errors}", created.Errors);

        return Failure(PaddleNotificationMessages.NotRecorded);
    }

    /// <summary>
    ///     Reads the three fields the record keeps (<c>notification_id</c>, <c>event_type</c>,
    ///     <c>occurred_at</c>), and nothing else of the body.
    /// </summary>
    private static bool TryRead(byte[] body, out PaddleNotification notification)
    {
        notification = new PaddleNotification();

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object
                || !TryGetText(root, "notification_id", out var notificationId)
                || !TryGetText(root, "event_type", out var eventType)
                || !TryGetText(root, "occurred_at", out var occurredAtText)
                || !DateTimeOffset.TryParse(occurredAtText, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out var occurredAt))
            {
                return false;
            }

            notification.NotificationId = notificationId;
            notification.EventType = eventType;
            notification.OccurredAt = occurredAt.ToUniversalTime();

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryGetText(JsonElement root, string name, out string value)
    {
        value = root.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()!.Trim()
            : string.Empty;

        return value.Length is > 0 and <= MaximumIdentifierLength;
    }

    /// <summary>Paddle's identifiers and event types are short; anything longer is not one of them.</summary>
    private const int MaximumIdentifierLength = 200;

    private static DataOutput<RecordPaddleNotificationCommandOutput?> Repeated()
    {
        MosaicMetrics.PaddleNotification("repeated");

        return Success(PaddleNotificationMessages.AlreadyRecorded);
    }

    private static DataOutput<RecordPaddleNotificationCommandOutput?> Success(string message) =>
        DataOutput<RecordPaddleNotificationCommandOutput?>.New
            .WithData(new RecordPaddleNotificationCommandOutput())
            .WithMessage(message);

    private static DataOutput<RecordPaddleNotificationCommandOutput?> Failure(string error) =>
        DataOutput<RecordPaddleNotificationCommandOutput?>.New.WithError(error);
}
