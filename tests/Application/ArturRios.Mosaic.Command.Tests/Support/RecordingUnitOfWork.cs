using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Data.Relational.Core.Transactions;
using ArturRios.Output;

namespace ArturRios.Mosaic.Command.Tests.Support;

/// <summary>
///     A unit of work over the fake repositories: it runs the work, and when the work throws answers the generic data
///     error, as EF Core's does, and records that it rolled back. The fakes keep what was written before the throw, so the
///     tests read <see cref="RolledBack" /> instead.
/// </summary>
public sealed class RecordingUnitOfWork : IAsyncUnitOfWork
{
    public int Transactions { get; private set; }

    public bool RolledBack { get; private set; }

    public async Task<ProcessOutput> ExecuteInTransactionAsync(Func<Task> work, CancellationToken ct = default)
    {
        Transactions++;

        try
        {
            await work();

            return ProcessOutput.New;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            RolledBack = true;

            return ProcessOutput.New.WithError(RelationalErrors.GenericMessage);
        }
    }

    public Task<DataOutput<TResult>> ExecuteInTransactionAsync<TResult>(Func<Task<TResult>> work,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<IDbTransactionHandle> BeginTransactionAsync(CancellationToken ct = default) =>
        throw new NotSupportedException();
}
