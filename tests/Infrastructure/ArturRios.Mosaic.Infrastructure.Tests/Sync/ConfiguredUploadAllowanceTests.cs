using ArturRios.Mosaic.Infrastructure.Sync;
using ArturRios.Mosaic.Shared.Accounts;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Infrastructure.Tests.Sync;

public class ConfiguredUploadAllowanceTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [UnitFact]
    public async Task GivenAServerWithoutPayments_WhenAnAccountsAllowanceIsAsked_ThenItUploadsWithinTheConfiguredLimits()
    {
        // Arrange
        var allowance = new ConfiguredUploadAllowance(new AccountLimits(false, 5000, 100));

        // Act
        var result = await allowance.ForAccountAsync(Guid.NewGuid(), Token);

        // Assert
        Assert.Equal(new UploadAllowance(true, false, 100, 5000), result);
    }

    [UnitFact]
    public async Task GivenAServerWithoutPaymentsOrLimits_WhenAnAccountsAllowanceIsAsked_ThenItUploadsWithoutLimits()
    {
        // Arrange
        var allowance = new ConfiguredUploadAllowance(AccountLimits.Unlimited);

        // Act
        var result = await allowance.ForAccountAsync(Guid.NewGuid(), Token);

        // Assert
        Assert.Equal(new UploadAllowance(true, false, null, null), result);
    }

    [UnitFact]
    public async Task GivenAServerWithPaymentsAndNoSubscriptionsYet_WhenAnAccountsAllowanceIsAsked_ThenItHasNoActiveOne()
    {
        // Arrange
        var allowance = new ConfiguredUploadAllowance(new AccountLimits(true, null));

        // Act
        var result = await allowance.ForAccountAsync(Guid.NewGuid(), Token);

        // Assert
        Assert.Equal(new UploadAllowance(false, true, null, null), result);
    }
}
