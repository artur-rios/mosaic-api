using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Output;
using ArturRios.Util.Test.Mock;

namespace ArturRios.Mosaic.Command.Tests.Support;

/// <summary>The fake repository, with its first <c>failures</c> updates refused with <c>error</c>.</summary>
public sealed class FailingSessionUpdates(
    AsyncFakeRepository<DeviceSession, long> inner,
    string error,
    int failures,
    Action? onFailure = null) : IAsyncRepository<DeviceSession, long>
{
    public int Updates { get; private set; }

    public async Task<DataOutput<DeviceSession>> UpdateAsync(DeviceSession entity, CancellationToken ct = default)
    {
        Updates++;

        if (Updates > failures)
        {
            return await inner.UpdateAsync(entity, ct);
        }

        onFailure?.Invoke();

        return DataOutput<DeviceSession>.New.WithError(error);
    }

    public IQueryable<DeviceSession> Query() => inner.Query();

    public Task<DataOutput<IEnumerable<DeviceSession>>> GetAllAsync(CancellationToken ct = default) =>
        inner.GetAllAsync(ct);

    public Task<DataOutput<DeviceSession?>> GetByIdAsync(long id, CancellationToken ct = default) =>
        inner.GetByIdAsync(id, ct);

    public Task<DataOutput<long>> CreateAsync(DeviceSession entity, CancellationToken ct = default) =>
        inner.CreateAsync(entity, ct);

    public Task<DataOutput<IEnumerable<long>>> CreateRangeAsync(IEnumerable<DeviceSession> entities,
        CancellationToken ct = default) => inner.CreateRangeAsync(entities, ct);

    public Task<DataOutput<IEnumerable<DeviceSession>>> UpdateRangeAsync(IEnumerable<DeviceSession> entities,
        CancellationToken ct = default) => inner.UpdateRangeAsync(entities, ct);

    public Task<DataOutput<long>> DeleteAsync(DeviceSession entity, CancellationToken ct = default) =>
        inner.DeleteAsync(entity, ct);

    public Task<DataOutput<IEnumerable<long>>> DeleteRangeAsync(IEnumerable<long> ids, CancellationToken ct = default) =>
        inner.DeleteRangeAsync(ids, ct);
}
