using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Query.Handlers;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Query.Tests.Handlers;

public class GetChangesQueryHandlerTests
{
    private readonly SyncVault _vault = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private GetChangesQueryHandler Handler() => new(_vault.Accounts, _vault.Items, _vault.Grants);

    private GetChangesQuery Query(long since = 0, int limit = GetChangesQuery.DefaultLimit,
        DeviceKind kind = DeviceKind.Full, Guid? deviceId = null) => new()
        {
            AccountId = _vault.Account.PublicId,
            DeviceId = deviceId ?? _vault.Laptop.PublicId,
            DeviceKind = kind,
            Since = since,
            Limit = limit
        };

    [UnitFact]
    public async Task GivenItemsChangedOverTime_WhenTheFeedIsRead_ThenEachItemAppearsOnceAtItsCurrentRevisionInOrder()
    {
        // Arrange
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        _vault.Store(first, size: 11);
        _vault.Store(second, size: 12, trashedAt: SyncVault.Now);
        _vault.Store(first, size: 13);

        // Act
        var output = await Handler().HandleAsync(Query(), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([ItemMessages.ChangesRead], output.Messages);
        Assert.Equal([(second, 2L), (first, 3L)], output.Data!.Changes.Select(x => (x.Id, x.Revision)));
        var trashed = output.Data.Changes[0];
        Assert.Equal(_vault.Personal.PublicId, trashed.ContentKeyId);
        Assert.Equal(12, trashed.Size);
        Assert.Equal(SyncVault.Now, trashed.TrashedAt);
        Assert.Equal(SyncVault.Now, trashed.UpdatedAt);
        Assert.Equal(3, output.Data.Cursor);
        Assert.False(output.Data.More);
    }

    [UnitFact]
    public async Task GivenAnItemDeletedPermanently_WhenTheFeedIsRead_ThenItIsListedAtItsDeletionAsDeletedAndEmpty()
    {
        // Arrange
        var kept = _vault.Store(Guid.NewGuid());
        var gone = _vault.Delete(Guid.NewGuid());

        // Act
        var output = await Handler().HandleAsync(Query(since: 1), Token);

        // Assert: a device that was offline since revision 1 learns of the deletion, and of nothing else.
        var change = Assert.Single(output.Data!.Changes);
        Assert.Equal(gone.PublicId, change.Id);
        Assert.Equal(3, change.Revision);
        Assert.Equal(SyncVault.Now, change.DeletedAt);
        Assert.Null(change.TrashedAt);
        Assert.Equal(0, change.Size);
        Assert.Equal(_vault.Personal.PublicId, change.ContentKeyId);
        Assert.Null(Assert.Single((await Handler().HandleAsync(Query(), Token)).Data!.Changes,
            x => x.Id == kept.PublicId).DeletedAt);
    }

    [UnitFact]
    public async Task GivenAnAgentDevice_WhenItemsAreDeletedPermanently_ThenItLearnsOnlyOfItsProjectsOnes()
    {
        // Arrange
        var agent = _vault.Device(DeviceKind.Agent, _vault.Project);
        var own = _vault.Store(Guid.NewGuid(), _vault.Project, trashedAt: SyncVault.Now);
        _vault.Account.DeleteItem(own, SyncVault.Now);
        _vault.Delete(Guid.NewGuid());

        // Act
        var output = await Handler().HandleAsync(Query(kind: DeviceKind.Agent, deviceId: agent.PublicId), Token);

        // Assert
        var change = Assert.Single(output.Data!.Changes);
        Assert.Equal(own.PublicId, change.Id);
        Assert.NotNull(change.DeletedAt);
    }

    [UnitFact]
    public async Task GivenACursor_WhenTheFeedIsRead_ThenOnlyItemsChangedAfterItAreListed()
    {
        // Arrange
        _vault.Store(Guid.NewGuid());
        var later = _vault.Store(Guid.NewGuid());

        // Act
        var output = await Handler().HandleAsync(Query(since: 1), Token);

        // Assert
        Assert.Equal([later.PublicId], output.Data!.Changes.Select(x => x.Id));
    }

    [UnitFact]
    public async Task GivenMoreChangesThanAPage_WhenTheFeedIsReadPageByPage_ThenEveryChangeArrivesOnceAndTheLastPageSaysSo()
    {
        // Arrange
        var ids = Enumerable.Range(0, 5).Select(_ => _vault.Store(Guid.NewGuid()).PublicId).ToList();

        // Act
        var page1 = (await Handler().HandleAsync(Query(limit: 2), Token)).Data!;
        var page2 = (await Handler().HandleAsync(Query(page1.Cursor, 2), Token)).Data!;
        var page3 = (await Handler().HandleAsync(Query(page2.Cursor, 2), Token)).Data!;

        // Assert
        Assert.Equal(ids, page1.Changes.Concat(page2.Changes).Concat(page3.Changes).Select(x => x.Id));
        Assert.True(page1.More);
        Assert.Equal(2, page1.Cursor);
        Assert.True(page2.More);
        Assert.False(page3.More);
        Assert.Equal(5, page3.Cursor);
    }

    [UnitFact]
    public async Task GivenNothingNewer_WhenTheFeedIsRead_ThenItIsEmptyAndTheCursorStays()
    {
        // Arrange
        _vault.Store(Guid.NewGuid());

        // Act
        var output = await Handler().HandleAsync(Query(since: 7), Token);

        // Assert
        Assert.True(output.Success);
        Assert.Empty(output.Data!.Changes);
        Assert.Equal(7, output.Data.Cursor);
        Assert.False(output.Data.More);
    }

    [UnitFact]
    public async Task GivenAnAgentDevice_WhenItReadsTheFeed_ThenItGetsOnlyItsProjectsItems()
    {
        // Arrange
        var agent = _vault.Device(DeviceKind.Agent, _vault.Project);
        _vault.Store(Guid.NewGuid());
        var project = _vault.Store(Guid.NewGuid(), _vault.Project);

        // Act
        var output = await Handler().HandleAsync(Query(kind: DeviceKind.Agent, deviceId: agent.PublicId), Token);

        // Assert
        Assert.Equal([project.PublicId], output.Data!.Changes.Select(x => x.Id));
    }

    [UnitFact]
    public async Task GivenAnotherAccountsItems_WhenTheFeedIsRead_ThenNoneIsListed()
    {
        // Arrange
        _vault.Store(Guid.NewGuid());
        var stranger = new GetChangesQuery { AccountId = Guid.NewGuid(), DeviceId = Guid.NewGuid() };

        // Act
        var output = await Handler().HandleAsync(stranger, Token);

        // Assert
        Assert.Equal([AccountMessages.AccountNotFound], output.Errors);
    }

    [UnitTheory]
    [InlineData(-1, 10, ItemMessages.SinceInvalid)]
    [InlineData(0, 0, ItemMessages.LimitInvalid)]
    [InlineData(0, 1001, ItemMessages.LimitInvalid)]
    public async Task GivenACursorOrLimitOutOfRange_WhenTheFeedIsRead_ThenItIsRefused(long since, int limit, string error)
    {
        // Act
        var output = await Handler().HandleAsync(Query(since, limit), Token);

        // Assert
        Assert.Equal([error], output.Errors);
    }

    [UnitTheory]
    [InlineData(DeviceKind.Full)]
    [InlineData(DeviceKind.Agent)]
    public async Task GivenAVaultTheServerDeleted_WhenTheFeedIsRead_ThenItIsGoneWithWhenItWasDeleted(DeviceKind kind)
    {
        // Arrange
        _vault.Account.VaultDeletedAt = SyncVault.Now.AddDays(-1);

        // Act
        var output = await Handler().HandleAsync(Query(kind: kind), Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([VaultMessages.VaultDeleted], output.Errors);
        Assert.Equal(SyncVault.Now.AddDays(-1), output.Data!.VaultDeletedAt);
        Assert.Empty(output.Data.Changes);
    }
}
