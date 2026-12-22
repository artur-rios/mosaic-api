using ArturRios.Data.Relational.Core.Entities;
using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Output;
using ArturRios.Util.Test.Mock;

namespace ArturRios.Mosaic.Command.Tests.Support;

/// <summary>
///     The fake repository, with its first <c>failures</c> updates refused with <c>error</c>, each after
///     <c>onFailure</c> has run: what another writer saving first looks like.
/// </summary>
public sealed class FlakyUpdates<T>(AsyncFakeRepository<T, long> inner, string error, int failures, Action? onFailure = null)
    : IAsyncRepository<T, long> where T : Entity<long>
{
    public int Updates { get; private set; }

    public async Task<DataOutput<T>> UpdateAsync(T entity, CancellationToken ct = default)
    {
        Updates++;

        if (Updates > failures)
        {
            return await inner.UpdateAsync(entity, ct);
        }

        onFailure?.Invoke();

        return DataOutput<T>.New.WithError(error);
    }

    public IQueryable<T> Query() => inner.Query();

    public Task<DataOutput<IEnumerable<T>>> GetAllAsync(CancellationToken ct = default) => inner.GetAllAsync(ct);

    public Task<DataOutput<T?>> GetByIdAsync(long id, CancellationToken ct = default) => inner.GetByIdAsync(id, ct);

    public Task<DataOutput<long>> CreateAsync(T entity, CancellationToken ct = default) => inner.CreateAsync(entity, ct);

    public Task<DataOutput<IEnumerable<long>>> CreateRangeAsync(IEnumerable<T> entities, CancellationToken ct = default) =>
        inner.CreateRangeAsync(entities, ct);

    public Task<DataOutput<IEnumerable<T>>> UpdateRangeAsync(IEnumerable<T> entities, CancellationToken ct = default) =>
        inner.UpdateRangeAsync(entities, ct);

    public Task<DataOutput<long>> DeleteAsync(T entity, CancellationToken ct = default) => inner.DeleteAsync(entity, ct);

    public Task<DataOutput<IEnumerable<long>>> DeleteRangeAsync(IEnumerable<long> ids, CancellationToken ct = default) =>
        inner.DeleteRangeAsync(ids, ct);
}
