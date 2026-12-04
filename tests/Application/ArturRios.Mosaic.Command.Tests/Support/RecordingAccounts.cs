using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Output;
using ArturRios.Util.Test.Mock;

namespace ArturRios.Mosaic.Command.Tests.Support;

/// <summary>
///     The fake account repository, recording each deletion in <c>steps</c> as <c>"delete"</c>, and refusing it with
///     <see cref="DeleteError" /> when one is set.
/// </summary>
public sealed class RecordingAccounts(AsyncFakeRepository<Account, long> inner, List<string> steps)
    : IAsyncRepository<Account, long>
{
    public string? DeleteError { get; set; }

    public async Task<DataOutput<long>> DeleteAsync(Account entity, CancellationToken ct = default)
    {
        steps.Add("delete");

        return DeleteError is null ? await inner.DeleteAsync(entity, ct) : DataOutput<long>.New.WithError(DeleteError);
    }

    public IQueryable<Account> Query() => inner.Query();

    public Task<DataOutput<IEnumerable<Account>>> GetAllAsync(CancellationToken ct = default) => inner.GetAllAsync(ct);

    public Task<DataOutput<Account?>> GetByIdAsync(long id, CancellationToken ct = default) => inner.GetByIdAsync(id, ct);

    public Task<DataOutput<long>> CreateAsync(Account entity, CancellationToken ct = default) =>
        inner.CreateAsync(entity, ct);

    public Task<DataOutput<IEnumerable<long>>> CreateRangeAsync(IEnumerable<Account> entities,
        CancellationToken ct = default) => inner.CreateRangeAsync(entities, ct);

    public Task<DataOutput<Account>> UpdateAsync(Account entity, CancellationToken ct = default) =>
        inner.UpdateAsync(entity, ct);

    public Task<DataOutput<IEnumerable<Account>>> UpdateRangeAsync(IEnumerable<Account> entities,
        CancellationToken ct = default) => inner.UpdateRangeAsync(entities, ct);

    public Task<DataOutput<IEnumerable<long>>> DeleteRangeAsync(IEnumerable<long> ids, CancellationToken ct = default) =>
        inner.DeleteRangeAsync(ids, ct);
}
