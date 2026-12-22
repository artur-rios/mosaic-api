using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Infrastructure.Security;
using ArturRios.Util.WebApi.Security.Interfaces;
using ArturRios.Util.WebApi.Security.Records;
using Microsoft.EntityFrameworkCore;

namespace ArturRios.Mosaic.WebApi.Security;

/// <summary>
///     The one token Util.WebApi's <c>AuthenticationMiddleware</c> accepts: a device session's access token
///     (IR-04), checked by <see cref="AccessTokenReader" />, whose device session has not ended (FR-AC-12, UC-05
///     AF-04). The refusal says nothing about why, so a caller cannot tell an expired token from a forged one or from
///     one of an ended session.
/// </summary>
/// <remarks>
///     The session is looked up on every protected request, by the device's unique public identifier, so an access
///     token stops working the moment its session ends (a used renewal token presented again, an identity no longer
///     active, and later sign-out and removal) or its device or account is deleted, not when it expires.
/// </remarks>
public sealed class DeviceSessionTokenValidator(AccessTokenReader reader) : ITokenValidator
{
    public const string Refusal = "The access token is invalid or expired.";

    public async Task<TokenValidationResult> ValidateAsync(string token, HttpContext context)
    {
        var identity = await reader.ReadAsync(token);

        if (identity is null)
        {
            return new TokenValidationResult(null, Refusal);
        }

        var sessions = context.RequestServices.GetRequiredService<IAsyncReadOnlyRepository<DeviceSession, long>>();
        var live = await sessions.Query().AnyAsync(session =>
            session.EndedAt == null
            && session.Device.PublicId == identity.DeviceId
            && session.Device.Account.PublicId == identity.AccountId, context.RequestAborted);

        return live
            ? new TokenValidationResult(new DeviceSessionUser(identity), null)
            : new TokenValidationResult(null, Refusal);
    }
}
