using ArturRios.Mosaic.Data.Configuration;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Util.Test.Attributes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace ArturRios.Mosaic.WebApi.Tests.Data;

/// <summary>
///     Closing an account deletes its row, and its foreign keys delete the rest (UC-08, FR-AC-15). These tests read the
///     model, so a table added later that belongs to an account but does not cascade from it, or that blocks the
///     account's deletion, fails here rather than surviving a closure.
/// </summary>
public class AppDbContextTests
{
    /// <summary>
    ///     The tables that hold nothing of any one account. A new table that is not an account's must be named here, on
    ///     purpose; any other must cascade from the account.
    /// </summary>
    private static readonly HashSet<Type> s_notAnAccounts =
    [
        // Paddle's notifications: an event's type and times, no body, and no account (FR-BL-04, NFR-10).
        typeof(PaddleNotification)
    ];

    private static IModel Model()
    {
        // Nothing connects to it: only the model is read.
        using var context = DesignTimeDbContextFactory.Create("Host=localhost;Database=mosaic;Username=placeholder");

        return context.Model;
    }

    [UnitFact]
    public void GivenTheModel_WhenEachTableIsWalkedFromTheAccount_ThenEveryTableButTheNamedOnesCascadesFromIt()
    {
        // Arrange
        var model = Model();

        // Act
        var owned = AccountOwnedTables.Of(model);

        // Assert
        Assert.All(model.GetEntityTypes().Where(entity => !s_notAnAccounts.Contains(entity.ClrType)),
            entity => Assert.True(owned.Contains(entity),
                $"{entity.GetTableName()} does not cascade from the account: closing an account would leave its rows."));
        Assert.Contains(model.FindEntityType(typeof(Device))!, owned);
        Assert.Contains(model.FindEntityType(typeof(DeviceSession))!, owned);
    }

    [UnitFact]
    public void GivenTheModel_WhenTheNamedTablesAreRead_ThenNoneOfThemNamesAnAccount()
    {
        // Arrange
        var model = Model();

        // Act
        var named = model.GetEntityTypes().Where(entity => s_notAnAccounts.Contains(entity.ClrType)).ToList();

        // Assert
        Assert.Equal(s_notAnAccounts.Count, named.Count);
        Assert.All(named, entity => Assert.DoesNotContain(entity.GetProperties(),
            property => property.Name.EndsWith("AccountId", StringComparison.Ordinal)));
        Assert.All(named, entity => Assert.DoesNotContain(AccountOwnedTables.Of(model), owned => owned == entity));
    }

    [UnitFact]
    public void GivenTheModel_WhenEveryForeignKeyToAnAccountsTableIsRead_ThenNoneCanBlockTheAccountsDeletion()
    {
        // Arrange
        var model = Model();
        var owned = AccountOwnedTables.Of(model);

        // Act
        var blocking = owned
            .SelectMany(entity => entity.GetReferencingForeignKeys())
            .Where(key => key.DeleteBehavior is not (DeleteBehavior.Cascade or DeleteBehavior.SetNull))
            .Select(key => $"{key.DeclaringEntityType.GetTableName()} → {key.PrincipalEntityType.GetTableName()}")
            .ToList();

        // Assert
        Assert.Empty(blocking);
    }
}
