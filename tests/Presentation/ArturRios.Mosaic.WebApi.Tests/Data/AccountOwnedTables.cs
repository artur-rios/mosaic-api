using ArturRios.Mosaic.Data.Configuration;
using ArturRios.Mosaic.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace ArturRios.Mosaic.WebApi.Tests.Data;

/// <summary>
///     The tables that belong to an account (UC-08, FR-AC-15), read from the model: the account's own, and every table
///     whose rows a chain of cascading foreign keys ties to an account, so that deleting the account deletes them.
/// </summary>
public static class AccountOwnedTables
{
    /// <summary>The entities that belong to an account, the account included.</summary>
    public static IReadOnlySet<IEntityType> Of(IModel model)
    {
        var account = model.FindEntityType(typeof(Account))!;
        var owned = new HashSet<IEntityType> { account };
        var walking = new Queue<IEntityType>([account]);

        while (walking.TryDequeue(out var principal))
        {
            foreach (var key in principal.GetReferencingForeignKeys())
            {
                if (key.DeleteBehavior == DeleteBehavior.Cascade && owned.Add(key.DeclaringEntityType))
                {
                    walking.Enqueue(key.DeclaringEntityType);
                }
            }
        }

        return owned;
    }

    /// <summary>How many rows each table that belongs to an account holds, by its name.</summary>
    public static async Task<IReadOnlyDictionary<string, int>> CountRowsAsync(AppDbContext database)
    {
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);

        foreach (var entity in Of(database.Model))
        {
            var table = entity.GetTableName()!;
#pragma warning disable EF1002 // The table's name comes from the model, not from input.
            counts[table] = await database.Database
                .SqlQueryRaw<int>($"SELECT count(*)::int AS \"Value\" FROM \"{table}\"")
                .SingleAsync(TestContext.Current.CancellationToken);
#pragma warning restore EF1002
        }

        return counts;
    }
}
