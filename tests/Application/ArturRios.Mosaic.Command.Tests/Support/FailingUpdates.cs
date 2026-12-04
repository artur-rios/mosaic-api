using ArturRios.Data.Relational.Core.Entities;
using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Output;
using ArturRios.Util.Test.Mock;

namespace ArturRios.Mosaic.Command.Tests.Support;

/// <summary>The fake repository, with every update it is asked for refused with <c>error</c> and nothing saved.</summary>
public sealed class FailingUpdates<T>(AsyncFakeRepository<T, long> inner, string error) : IAsyncRepository<T, long>
    where T : Entity<long>
{
    public int Updates { get; private set; }

    public Task<DataOutput<T>> UpdateAsync(T entity, CancellationToken ct = default)
    {
        Updates++;

        return Task.FromResult(DataOutput<T>.New.WithError(error));
    }

    public IQueryable<T> Query() => inner.Query();

    public Task<DataOutput<IEnumerable<T>>> GetAllAsync(CancellationToken ct = default) => inner.GetAllAsync(ct);

    public Task<DataOutput<T?>> GetByIdAsync(long id, CancellationToken ct = default) => inner.GetByIdAsync(id, ct);

    public Task<DataOutput<long>> CreateAsync(T entity, CancellationToken ct = default) => inner.CreateAsync(entity, ct);

    public Task<DataOutput<IEnumerable<long>>> CreateRangeAsync(IEnumerable<T> entities, CancellationToken ct = default) =>
        inner.CreateRangeAsync(entities, ct);

    public Task<DataOutput<IEnumerable<T>>> UpdateRangeAsync(IEnumerable<T> entities, CancellationToken ct = default) =>
        Task.FromResult(DataOutput<IEnumerable<T>>.New.WithError(error));

    public Task<DataOutput<long>> DeleteAsync(T entity, CancellationToken ct = default) => inner.DeleteAsync(entity, ct);

    public Task<DataOutput<IEnumerable<long>>> DeleteRangeAsync(IEnumerable<long> ids, CancellationToken ct = default) =>
        inner.DeleteRangeAsync(ids, ct);
}
