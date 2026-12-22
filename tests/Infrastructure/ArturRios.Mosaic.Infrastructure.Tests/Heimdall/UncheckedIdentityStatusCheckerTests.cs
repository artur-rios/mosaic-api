using ArturRios.Mosaic.Infrastructure.Heimdall;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Infrastructure.Tests.Heimdall;

public class UncheckedIdentityStatusCheckerTests
{
    [UnitFact]
    public async Task GivenAnyIdentity_WhenChecked_ThenItIsNotCheckedRatherThanReportedActive()
    {
        // Arrange
        var checker = new UncheckedIdentityStatusChecker();

        // Act
        var status = await checker.CheckAsync(Guid.NewGuid(), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(IdentityStatus.NotChecked, status);
    }
}
