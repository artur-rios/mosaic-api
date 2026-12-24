using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Query.Handlers;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Query.Output;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Moq;

namespace ArturRios.Mosaic.Query.Tests.Handlers;

public class GetAccountQueryHandlerTests
{
    private static readonly DateTimeOffset s_created = new(2026, 12, 1, 9, 30, 0, TimeSpan.Zero);

    private readonly AsyncFakeRepository<Account, long> _accounts = new();

    private readonly Mock<IUploadAllowance> _allowance = new();

    private GetAccountQueryHandler Handler(UploadAllowance? allowance = null)
    {
        _allowance.Setup(x => x.ForAccountAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(allowance ?? new UploadAllowance(true, false, null, null));

        return new GetAccountQueryHandler(_accounts, _allowance.Object);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<Account> AccountAsync(string? name = "Ada Lovelace", string? email = "ada@example.com",
        long storedBytes = 0)
    {
        var account = Account.Open(Guid.NewGuid(), s_created);
        account.RefreshIdentity(name, email, true);
        account.StoredBytes = storedBytes;
        await _accounts.CreateAsync(account, Token);

        return account;
    }

    private static GetAccountQuery Query(Account account, DeviceKind kind = DeviceKind.Full) =>
        new() { AccountId = account.PublicId, DeviceKind = kind };

    [UnitFact]
    public async Task GivenAFullDeviceOfTheAccount_WhenItReadsTheAccount_ThenItGetsTheNameEmailCreationDateAndStorage()
    {
        // Arrange
        var account = await AccountAsync(storedBytes: 1234);

        // Act
        var output = await Handler().HandleAsync(Query(account), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([AccountMessages.AccountRead], output.Messages);
        var details = output.Data!;
        Assert.Equal("Ada Lovelace", details.Name);
        Assert.Equal("ada@example.com", details.Email);
        Assert.Equal(s_created, details.CreatedAt);
        Assert.Equal(1234, details.Storage.StoredBytes);
    }

    [UnitFact]
    public async Task GivenAnAccountMadeBeforeNamesWereKept_WhenRead_ThenItHasNoNameOrEmailYet()
    {
        // Arrange
        var account = await AccountAsync(name: null, email: null);

        // Act
        var output = await Handler().HandleAsync(Query(account), Token);

        // Assert
        Assert.True(output.Success);
        Assert.Null(output.Data!.Name);
        Assert.Null(output.Data.Email);
    }

    [UnitFact]
    public async Task GivenAServerWithoutPayments_WhenTheAccountIsRead_ThenItHasNoPlanSection()
    {
        // Arrange
        var account = await AccountAsync();

        // Act
        var output = await Handler(new UploadAllowance(true, false, null, null)).HandleAsync(Query(account), Token);

        // Assert
        Assert.Null(output.Data!.Plan);
    }

    [UnitFact]
    public async Task GivenAServerWithPayments_WhenAnAccountWithoutASubscriptionIsRead_ThenItsPlanSectionSaysNoPlan()
    {
        // Arrange
        var account = await AccountAsync();

        // Act
        var output = await Handler(new UploadAllowance(false, true, null, null)).HandleAsync(Query(account), Token);

        // Assert
        var plan = Assert.IsType<AccountPlanOutput>(output.Data!.Plan);
        Assert.Null(plan.Plan);
        Assert.Null(plan.RenewsAt);
        Assert.Null(output.Data.Storage.QuotaBytes);
        Assert.Null(output.Data.Storage.ItemBytes);
    }

    [UnitFact]
    public async Task GivenAServerWithPayments_WhenASubscribedAccountIsRead_ThenItsPlanSectionHasThePlanAndRenewal()
    {
        // Arrange
        var account = await AccountAsync();
        var renewsAt = s_created.AddMonths(1);

        // Act
        var output = await Handler(new UploadAllowance(true, true, 200, 10000, "SyncPlus", renewsAt))
            .HandleAsync(Query(account), Token);

        // Assert
        var plan = Assert.IsType<AccountPlanOutput>(output.Data!.Plan);
        Assert.Equal("SyncPlus", plan.Plan);
        Assert.Equal(renewsAt, plan.RenewsAt);
        Assert.Equal(10000, output.Data.Storage.QuotaBytes);
        Assert.Equal(200, output.Data.Storage.ItemBytes);
    }

    [UnitFact]
    public async Task GivenAServerWithPayments_WhenAnAccountWithAGrantIsRead_ThenItsPlanSectionSaysItIsGranted()
    {
        // Arrange
        var account = await AccountAsync();

        // Act
        var output = await Handler(new UploadAllowance(true, true, 200, 10000, "SyncPro", null, Granted: true))
            .HandleAsync(Query(account), Token);

        // Assert
        var plan = Assert.IsType<AccountPlanOutput>(output.Data!.Plan);
        Assert.Equal("SyncPro", plan.Plan);
        Assert.Null(plan.RenewsAt);
        Assert.True(plan.Granted);
    }

    [UnitTheory]
    [InlineData(null)]
    [InlineData(1L)]
    [InlineData(5_368_709_120L)]
    public async Task GivenAServerWithoutPayments_WhenTheAccountIsRead_ThenItsQuotaIsTheConfiguredOne(long? quota)
    {
        // Arrange
        var account = await AccountAsync();

        // Act
        var output = await Handler(new UploadAllowance(true, false, null, quota)).HandleAsync(Query(account), Token);

        // Assert
        Assert.Equal(quota, output.Data!.Storage.QuotaBytes);
    }

    [UnitTheory]
    [InlineData(null)]
    [InlineData(1L)]
    [InlineData(2_097_152L)]
    public async Task GivenAServerWithoutPayments_WhenTheAccountIsRead_ThenItsItemLimitIsTheOneUploadsAreHeldTo(long? item)
    {
        // Arrange
        var account = await AccountAsync();

        // Act
        var output = await Handler(new UploadAllowance(true, false, item, 5_368_709_120L)).HandleAsync(Query(account), Token);

        // Assert
        Assert.Equal(item, output.Data!.Storage.ItemBytes);
        Assert.Equal(5_368_709_120L, output.Data.Storage.QuotaBytes);
    }

    [UnitFact]
    public async Task GivenAnAccount_WhenItIsRead_ThenItsLimitsAreTheUploadAllowanceOfThatAccount()
    {
        // Arrange
        var account = await AccountAsync();
        var handler = Handler();

        // Act
        await handler.HandleAsync(Query(account), Token);

        // Assert
        _allowance.Verify(x => x.ForAccountAsync(account.PublicId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [UnitFact]
    public async Task GivenAnAgentDevice_WhenItReadsTheAccount_ThenItIsRefusedAndGetsNothing()
    {
        // Arrange
        var account = await AccountAsync();

        // Act
        var output = await Handler().HandleAsync(Query(account, DeviceKind.Agent), Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([AccountMessages.AgentDeviceRefused], output.Errors);
        Assert.Null(output.Data);
        _allowance.Verify(x => x.ForAccountAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [UnitFact]
    public async Task GivenTwoAccounts_WhenOneIsRead_ThenOnlyItsOwnDetailsAreReturned()
    {
        // Arrange
        var mine = await AccountAsync();
        await AccountAsync("Grace Hopper", "grace@example.com", 99);

        // Act
        var output = await Handler().HandleAsync(Query(mine), Token);

        // Assert
        Assert.Equal("ada@example.com", output.Data!.Email);
        Assert.Equal(0, output.Data.Storage.StoredBytes);
    }

    [UnitFact]
    public async Task GivenAnAccountThatNoLongerExists_WhenRead_ThenItIsNotFound()
    {
        // Act
        var output = await Handler().HandleAsync(new GetAccountQuery { AccountId = Guid.NewGuid() }, Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([AccountMessages.AccountNotFound], output.Errors);
    }
}
