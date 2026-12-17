using ArturRios.Mosaic.Infrastructure.Billing;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Infrastructure.Tests.Billing;

public class NoSubscriptionCancellerTests
{
    [UnitFact]
    public async Task GivenAnyAccount_WhenItsSubscriptionIsCancelled_ThenThereIsNothingToCancel()
    {
        // Arrange
        var canceller = new NoSubscriptionCanceller();

        // Act
        var cancelled = await canceller.CancelAsync(Guid.NewGuid(), TestContext.Current.CancellationToken);

        // Assert
        Assert.True(cancelled);
    }
}
