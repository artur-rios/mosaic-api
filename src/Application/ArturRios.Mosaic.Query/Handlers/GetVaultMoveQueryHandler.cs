using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mediator.Query.Interfaces;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Moving;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;

namespace ArturRios.Mosaic.Query.Handlers;

/// <summary>
///     Returns where the calling device's account's vault was moved (UC-55 step 5), with the device that moved it, so the
///     device connects to the new remote; that it was not moved, otherwise. Every device of the account may ask, an agent
///     device included: it stops syncing here too.
/// </summary>
public class GetVaultMoveQueryHandler(IAsyncReadOnlyRepository<VaultMove, long> moves)
    : IQueryHandlerAsync<GetVaultMoveQuery, VaultMoveQueryOutput>
{
    public async Task<DataOutput<VaultMoveQueryOutput?>> HandleAsync(GetVaultMoveQuery query,
        CancellationToken cancellationToken = default)
    {
        var moved = await moves.Query()
            .Where(x => x.Account.PublicId == query.AccountId)
            .Select(VaultMoveOutput.Projection)
            .FirstOrDefaultAsync(cancellationToken);

        var output = DataOutput<VaultMoveQueryOutput?>.New;

        return moved is null
            ? output.WithError(VaultMessages.VaultNotMoved)
            : output.WithData(new VaultMoveQueryOutput { Moved = moved }).WithMessage(VaultMessages.VaultMoveRead);
    }
}
