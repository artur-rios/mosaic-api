using ArturRios.Mosaic.Infrastructure.Heimdall;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Infrastructure.Tests.Heimdall;

public class UnrelayedGoogleSignOutTests
{
    [UnitFact]
    public async Task GivenAnyIdentity_WhenItsSignOutIsRelayed_ThenNothingIsSentAndNothingFails()
    {
        // Arrange
        var relay = new UnrelayedGoogleSignOut();

        // Act
        var relaying = relay.RelayAsync(Guid.NewGuid(), TestContext.Current.CancellationToken);
        await relaying;

        // Assert
        Assert.True(relaying.IsCompletedSuccessfully);
    }
}
