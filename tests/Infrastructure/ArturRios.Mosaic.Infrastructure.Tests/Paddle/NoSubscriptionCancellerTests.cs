using ArturRios.Mosaic.Infrastructure.Paddle;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Infrastructure.Tests.Paddle;

public class NoSubscriptionCancellerTests
{
    [UnitFact]
    public async Task GivenAnyAccount_WhenItsSubscriptionIsCancelled_ThenItIsLeftWithoutOneAndPaddleIsNotCalled()
    {
        // Arrange
        var canceller = new NoSubscriptionCanceller();

        // Act
        var cancelled = await canceller.CancelAsync(Guid.NewGuid(), TestContext.Current.CancellationToken);

        // Assert
        Assert.True(cancelled);
    }
}
