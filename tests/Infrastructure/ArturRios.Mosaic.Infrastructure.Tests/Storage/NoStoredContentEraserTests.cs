using ArturRios.Mosaic.Infrastructure.Storage;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Infrastructure.Tests.Storage;

public class NoStoredContentEraserTests
{
    [UnitFact]
    public async Task GivenAnyAccount_WhenItsContentsAreErased_ThenNothingFails()
    {
        // Arrange
        var eraser = new NoStoredContentEraser();

        // Act
        var erasing = eraser.EraseAsync(Guid.NewGuid(), TestContext.Current.CancellationToken);
        await erasing;

        // Assert
        Assert.True(erasing.IsCompletedSuccessfully);
    }
}
