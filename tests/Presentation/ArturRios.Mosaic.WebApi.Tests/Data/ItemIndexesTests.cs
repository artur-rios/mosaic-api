using ArturRios.Mosaic.Data.Configuration;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Util.Test.Attributes;
using Microsoft.EntityFrameworkCore;

namespace ArturRios.Mosaic.WebApi.Tests.Data;

public class ItemIndexesTests
{
    [UnitFact]
    public void GivenTheModel_WhenTheItemsIndexesAreRead_ThenOnlyTheItemsInTheTrashAreIndexedInKeyOrderForThePurge()
    {
        // Arrange: nothing connects to it; only the model is read.
        using var context = DesignTimeDbContextFactory.Create("Host=localhost;Database=mosaic;Username=placeholder");
        var item = context.Model.FindEntityType(typeof(Item))!;

        // Act
        var index = Assert.Single(item.GetIndexes(), x => x.GetDatabaseName() == "ix_item_in_trash");

        // Assert: the daily purge (UC-53) walks these by key, and reads no item out of the Trash to find them.
        Assert.Equal([nameof(Item.Id)], index.Properties.Select(x => x.Name));
        Assert.Equal("trashed_at IS NOT NULL", index.GetFilter());
        Assert.False(index.IsUnique);
    }
}
