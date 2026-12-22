using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using ArturRios.Mosaic.Data.Configuration;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.WebApi.Controllers;
using ArturRios.Util.Test.Functional;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ArturRios.Mosaic.WebApi.Tests.Support;

/// <summary>The sync endpoints' requests (UC-15), as a device sends them, for the functional tests.</summary>
public static class ItemRequests
{
    /// <summary>A signature of the right length; the server keeps it and never checks what it signs (FR-SY-21).</summary>
    public static readonly string Signature = Convert.ToBase64String([.. Enumerable.Repeat((byte)8, 64)]);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public sealed record Answer(HttpStatusCode Status, JsonElement Body, HttpResponseMessage Response)
    {
        public JsonElement Data => Body.GetProperty("data");

        public List<string?> Errors => [.. Body.GetProperty("errors").EnumerateArray().Select(error => error.GetString())];
    }

    /// <summary>Gives the account of <paramref name="deviceId" /> a content key, as creating the vault does.</summary>
    public static async Task<Guid> ContentKeyAsync(WebApiHost<Program> server, Guid deviceId,
        ContentKeyKind kind = ContentKeyKind.Personal)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var device = await database.Devices.SingleAsync(x => x.PublicId == deviceId, Token);
        var key = new ContentKey
        {
            PublicId = Guid.NewGuid(),
            AccountId = device.AccountId,
            Kind = kind,
            WrappedKey = [.. Enumerable.Repeat((byte)4, 73)]
        };
        database.ContentKeys.Add(key);
        await database.SaveChangesAsync(Token);

        return key.PublicId;
    }

    /// <summary>Gives the account <paramref name="accountId" /> a personal content key, as creating the vault does.</summary>
    public static async Task<Guid> ContentKeyOfAccountAsync(WebApiHost<Program> server, Guid accountId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var account = await database.Accounts.SingleAsync(x => x.PublicId == accountId, Token);
        var key = new ContentKey
        {
            PublicId = Guid.NewGuid(),
            AccountId = account.Id,
            Kind = ContentKeyKind.Personal,
            WrappedKey = [.. Enumerable.Repeat((byte)4, 73)]
        };
        database.ContentKeys.Add(key);
        await database.SaveChangesAsync(Token);

        return key.PublicId;
    }

    /// <summary>Seals the content key <paramref name="contentKeyId" /> to the device <paramref name="deviceId" />.</summary>
    public static async Task GrantAsync(WebApiHost<Program> server, Guid deviceId, Guid contentKeyId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var device = await database.Devices.SingleAsync(x => x.PublicId == deviceId, Token);
        var key = await database.ContentKeys.SingleAsync(x => x.PublicId == contentKeyId, Token);
        database.DeviceKeyGrants.Add(new DeviceKeyGrant
        {
            DeviceId = device.Id,
            Kind = DeviceKeyGrantKind.ContentKey,
            ContentKeyId = key.Id,
            SealedKey = [.. Enumerable.Repeat((byte)5, 80)]
        });
        await database.SaveChangesAsync(Token);
    }

    /// <summary><c>PUT /api/items/{id}</c> with <paramref name="content" /> as the body.</summary>
    public static async Task<Answer> UploadAsync(WebApiHost<Program> server, string? accessToken, Guid itemId,
        byte[] content, Guid contentKeyId, long? baseRevision = null, DateTimeOffset? trashedAt = null,
        string? signature = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/items/{itemId}");
        request.Content = new ByteArrayContent(content);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Headers.Add(ItemHeaders.ContentKey, contentKeyId.ToString());
        request.Headers.Add(ItemHeaders.Signature, signature ?? Signature);

        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        if (baseRevision is { } number)
        {
            request.Headers.Add(ItemHeaders.BaseRevision, number.ToString(CultureInfo.InvariantCulture));
        }

        if (trashedAt is { } trashed)
        {
            request.Headers.Add(ItemHeaders.TrashedAt, trashed.ToString("O", CultureInfo.InvariantCulture));
        }

        return await SendAsync(server, request);
    }

    /// <summary><c>GET /api/changes?since=&amp;limit=</c>.</summary>
    public static async Task<Answer> ChangesAsync(WebApiHost<Program> server, string? accessToken, long? since = null,
        int? limit = null)
    {
        var query = string.Join('&', new[]
        {
            since is null ? null : $"since={since}", limit is null ? null : $"limit={limit}"
        }.Where(part => part is not null));
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/changes{(query.Length > 0 ? "?" + query : "")}");

        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        return await SendAsync(server, request);
    }

    /// <summary><c>GET /api/items/{id}/content</c>: the status, the body's bytes and the response, for its headers.</summary>
    public static async Task<(HttpStatusCode Status, byte[] Body, HttpResponseMessage Response)> DownloadAsync(
        WebApiHost<Program> server, string? accessToken, Guid itemId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/items/{itemId}/content");

        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        var response = await server.Client.SendAsync(request, Token);

        return (response.StatusCode, await response.Content.ReadAsByteArrayAsync(Token), response);
    }

    /// <summary><c>DELETE /api/items/{id}</c> (UC-52).</summary>
    public static async Task<Answer> DeleteAsync(WebApiHost<Program> server, string? accessToken, Guid itemId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, $"/api/items/{itemId}");

        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        return await SendAsync(server, request);
    }

    private static async Task<Answer> SendAsync(WebApiHost<Program> server, HttpRequestMessage request)
    {
        var response = await server.Client.SendAsync(request, Token);
        var text = await response.Content.ReadAsStringAsync(Token);

        return new Answer(response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement,
            response);
    }
}
