using System.Globalization;
using ArturRios.Mediator.Command;
using ArturRios.Mediator.Query;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.WebApi.Filters;
using ArturRios.Mosaic.WebApi.Security;
using ArturRios.Output;
using ArturRios.Util.WebApi.AspNetCore;
using ArturRios.Util.WebApi.Security.Extensions;
using Microsoft.AspNetCore.Mvc;

namespace ArturRios.Mosaic.WebApi.Controllers;

/// <summary>
///     The item endpoints of sync (System Requirements Document §5.5, UC-15, UC-52): uploading an item's revision,
///     downloading an item's current one, and deleting an item in the Trash for good.
/// </summary>
/// <remarks>
///     <para>
///         An item's content is encrypted on the device with its content key before it leaves it (FR-SY-03): the server
///         stores and serves bytes it cannot read, as the request's and the response's raw body
///         (<c>application/octet-stream</c>), and what it needs to know of them travels in <see cref="ItemHeaders" />.
///         Refusals answer with Mosaic's usual JSON envelope.
///     </para>
///     <para>
///         The account and the calling device are the ones the device's access token names. Nothing is logged of a body,
///         and the answers are never stored by a cache.
///     </para>
/// </remarks>
[Route("api/items")]
public class ItemsController(CommandMediator commands, QueryMediator queries) : Controller
{
    /// <summary>
    ///     <c>PUT /api/items/{id}</c> (UC-15 steps 2–3, FR-SY-01, FR-SY-02, FR-SY-13, FR-SY-14, FR-SY-22, FR-BL-02): stores
    ///     the body as the item's new revision, with <c>Mosaic-Content-Key</c>, <c>Mosaic-Signature</c>, and
    ///     <c>Mosaic-Base-Revision</c> (absent for a new item) and <c>Mosaic-Trashed-At</c> (absent when it is not in the
    ///     Trash). 200 with <c>{ id, revision, size }</c>; 400 for a malformed header or an unknown content key; 401
    ///     without a valid access token; 402 without an active subscription on the hosted server (AF-10); 403 for an agent
    ///     device outside its projects or deleting (AF-09); 409 with <c>{ currentRevision }</c> when the base is not the
    ///     current revision (AF-01); 410 when the item was deleted permanently (UC-52), whatever the base; 413 with
    ///     <c>{ size, itemBytes }</c> past the item limit (AF-05) or <c>{ size, storedBytes, quotaBytes }</c> past the quota
    ///     (AF-04), both with <c>paymentsEnabled</c>; 503 when it cannot be stored now.
    /// </summary>
    /// <remarks>
    ///     The server's request size limit is lifted here: the item limit and the quota bound the body instead, counted
    ///     while it is written to the storage volume.
    /// </remarks>
    [RefusedOnceMoved]
    [HttpPut]
    [Route("{id:guid}")]
    [DisableRequestSizeLimit]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<UploadItemCommandOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<UploadItemCommandOutput>>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<UploadItemCommandOutput>>(StatusCodes.Status402PaymentRequired)]
    [ProducesResponseType<DataOutput<UploadItemCommandOutput>>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<DataOutput<UploadItemCommandOutput>>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<DataOutput<UploadItemCommandOutput>>(StatusCodes.Status410Gone)]
    [ProducesResponseType<DataOutput<UploadItemCommandOutput>>(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType<DataOutput<UploadItemCommandOutput>>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Upload([FromRoute] Guid id)
    {
        var device = HttpContext.GetUser<DeviceSessionUser>()!;

        if (ReadHeaders() is { } problem)
        {
            return DataOutput<UploadItemCommandOutput?>.New
                .WithData(new UploadItemCommandOutput { Id = id })
                .WithError(problem)
                .ToActionResult(statusMap: ItemMessageMap.Statuses).Result!;
        }

        // Not with the request's token once the body is read: an upload that has begun is stored or refused as one.
        var output = await commands.ExecuteCommandAsync<UploadItemCommand, UploadItemCommandOutput>(
            new UploadItemCommand
            {
                AccountId = device.AccountId,
                DeviceId = device.DeviceId,
                DeviceKind = device.Kind,
                ItemId = id,
                BaseRevision = _baseRevision,
                ContentKeyId = _contentKey,
                Signature = Request.Headers[ItemHeaders.Signature].ToString(),
                TrashedAt = _trashedAt,
                Content = Request.Body,
                ContentLength = Request.ContentLength
            }, CancellationToken.None);

        return output.ToActionResult(statusMap: ItemMessageMap.Statuses).Result!;
    }

    /// <summary>
    ///     <c>DELETE /api/items/{id}</c> (UC-52 step 2, FR-TR-04, FR-SY-22): deletes an item in the Trash permanently. Its
    ///     encrypted content leaves the storage volume, its revision the database and its size the account's stored total;
    ///     it stays in the change feed as a tombstone with <c>deletedAt</c>, at the revision number its deletion took, and
    ///     the account's other devices are told <c>ItemsChanged</c>. 200 with <c>{ id, revision }</c>; 401 without a
    ///     valid access token; 403 for an agent device (AF-03); 404 when the vault has no such item, another account's
    ///     (AF-02) and one deleted already included; 409 with <c>{ currentRevision }</c> when it is not in the Trash, a
    ///     restoring on another device having arrived first; 503 when it cannot be deleted now, with nothing changed.
    /// </summary>
    [RefusedOnceMoved]
    [HttpDelete]
    [Route("{id:guid}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<DataOutput<DeleteItemCommandOutput>>(StatusCodes.Status200OK)]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<DeleteItemCommandOutput>>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<DataOutput<DeleteItemCommandOutput>>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<DataOutput<DeleteItemCommandOutput>>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<DataOutput<DeleteItemCommandOutput>>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Delete([FromRoute] Guid id)
    {
        var device = HttpContext.GetUser<DeviceSessionUser>()!;

        // Not with the request's token: a deletion that has begun is saved or refused, even if the device stops waiting.
        var output = await commands.ExecuteCommandAsync<DeleteItemCommand, DeleteItemCommandOutput>(
            new DeleteItemCommand
            {
                AccountId = device.AccountId,
                DeviceId = device.DeviceId,
                DeviceKind = device.Kind,
                ItemId = id
            }, CancellationToken.None);

        return output.ToActionResult(statusMap: ItemMessageMap.Statuses).Result!;
    }

    /// <summary>
    ///     <c>GET /api/items/{id}/content</c> (UC-15 step 5, FR-SY-21, FR-SY-22): the item's current revision, its encrypted
    ///     content as the body and <c>Mosaic-Revision</c>, <c>Mosaic-Base-Revision</c>, <c>Mosaic-Content-Key</c>,
    ///     <c>Mosaic-Device</c>, <c>Mosaic-Signature</c> and <c>Mosaic-Trashed-At</c> in the headers, which the device
    ///     verifies before it applies it. 401 without a valid access token; 403 for an agent device outside its projects;
    ///     404 when the vault has no such item; 503 when its content cannot be read now.
    /// </summary>
    [HttpGet]
    [Route("{id:guid}/content")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(FileStreamResult))]
    [ProducesResponseType<DataOutput<object>>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<DataOutput<ItemContentQueryOutput>>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<DataOutput<ItemContentQueryOutput>>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<DataOutput<ItemContentQueryOutput>>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Content([FromRoute] Guid id)
    {
        var device = HttpContext.GetUser<DeviceSessionUser>()!;

        var output = await queries.ExecuteQueryAsync<GetItemContentQuery, ItemContentQueryOutput>(
            new GetItemContentQuery
            {
                AccountId = device.AccountId,
                DeviceId = device.DeviceId,
                DeviceKind = device.Kind,
                ItemId = id
            }, HttpContext.RequestAborted);

        if (!output.Success || output.Data?.Content is not { } content)
        {
            return output.ToActionResult(statusMap: ItemMessageMap.Statuses).Result!;
        }

        var item = output.Data;
        var headers = Response.Headers;
        headers[ItemHeaders.Revision] = item.Revision.ToString(CultureInfo.InvariantCulture);
        headers[ItemHeaders.ContentKey] = item.ContentKeyId.ToString();
        headers[ItemHeaders.Device] = item.DeviceId.ToString();
        headers[ItemHeaders.Signature] = item.Signature;

        if (item.BaseRevision is { } baseRevision)
        {
            headers[ItemHeaders.BaseRevision] = baseRevision.ToString(CultureInfo.InvariantCulture);
        }

        if (item.TrashedAt is { } trashedAt)
        {
            headers[ItemHeaders.TrashedAt] = trashedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        }

        return File(content, "application/octet-stream");
    }

    private long? _baseRevision;
    private Guid _contentKey;
    private DateTimeOffset? _trashedAt;

    /// <summary>Reads the upload's headers; the message of the first malformed one, or <see langword="null" />.</summary>
    private string? ReadHeaders()
    {
        var headers = Request.Headers;

        if (headers[ItemHeaders.BaseRevision].ToString() is { Length: > 0 } baseText)
        {
            if (!long.TryParse(baseText, NumberStyles.None, CultureInfo.InvariantCulture, out var baseRevision))
            {
                return ItemMessages.BaseRevisionInvalid;
            }

            _baseRevision = baseRevision;
        }

        if (!Guid.TryParse(headers[ItemHeaders.ContentKey].ToString(), out _contentKey))
        {
            return ItemMessages.ContentKeyRequired;
        }

        if (headers[ItemHeaders.TrashedAt].ToString() is { Length: > 0 } trashedText)
        {
            if (!DateTimeOffset.TryParse(trashedText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind,
                    out var trashedAt))
            {
                return ItemMessages.TrashedAtInvalid;
            }

            // Only the instant counts (UC-53): the database keeps it in UTC, whatever offset the device's clock wrote.
            _trashedAt = trashedAt.ToUniversalTime();
        }

        return null;
    }
}
