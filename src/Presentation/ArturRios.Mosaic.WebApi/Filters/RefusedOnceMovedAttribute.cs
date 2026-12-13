using ArturRios.Mediator.Query;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.WebApi.Security;
using ArturRios.Output;
using ArturRios.Util.WebApi.Security.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace ArturRios.Mosaic.WebApi.Filters;

/// <summary>
///     Marks an endpoint that changes the vault or syncs it: once the calling device's vault was moved to another remote
///     (UC-55 step 5), it answers 410 with <c>{ moved: { kind, address, movedAt, deviceId, deviceName } }</c>, so the
///     device stops syncing here and connects to the new remote. What the server holds stays readable for download
///     (AF-04): reads are never marked.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class RefusedOnceMovedAttribute : Attribute, IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (context.HttpContext.GetUser<DeviceSessionUser>() is { } device)
        {
            var queries = context.HttpContext.RequestServices.GetRequiredService<QueryMediator>();
            var move = await queries.ExecuteQueryAsync<GetVaultMoveQuery, VaultMoveQueryOutput>(
                new GetVaultMoveQuery { AccountId = device.AccountId }, context.HttpContext.RequestAborted);

            if (move.Success && move.Data is { } moved)
            {
                context.Result = new ObjectResult(DataOutput<VaultMoveQueryOutput?>.New
                    .WithData(moved)
                    .WithError(VaultMessages.VaultMoved))
                {
                    StatusCode = VaultMessageMap.Gone
                };

                return;
            }
        }

        await next();
    }
}
