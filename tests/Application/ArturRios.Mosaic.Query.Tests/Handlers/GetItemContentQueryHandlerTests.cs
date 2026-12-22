using System.Text;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Query.Handlers;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Storage;
using ArturRios.Util.Test.Attributes;
using Moq;

namespace ArturRios.Mosaic.Query.Tests.Handlers;

public class GetItemContentQueryHandlerTests
{
    private readonly SyncVault _vault = new();
    private readonly Mock<IContentStorage> _storage = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private GetItemContentQueryHandler Handler() => new(_vault.Accounts, _vault.Items, _vault.Grants, _storage.Object);

    private GetItemContentQuery Query(Guid itemId, DeviceKind kind = DeviceKind.Full, Guid? deviceId = null) => new()
    {
        AccountId = _vault.Account.PublicId,
        DeviceId = deviceId ?? _vault.Laptop.PublicId,
        DeviceKind = kind,
        ItemId = itemId
    };

    private void Holds(string key, string text) =>
        _storage.Setup(x => x.OpenReadAsync(key, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(Encoding.UTF8.GetBytes(text)));

    [UnitFact]
    public async Task GivenAnItem_WhenItsContentIsRead_ThenItIsTheCurrentRevisionWithWhatVerifiesIt()
    {
        // Arrange
        var id = Guid.NewGuid();
        _vault.Store(id);
        var item = _vault.Store(id, trashedAt: SyncVault.Now, size: 9);
        Holds(item.Revision.StorageKey, "encrypted");

        // Act
        var output = await Handler().HandleAsync(Query(id), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([ItemMessages.ItemRead], output.Messages);
        var data = output.Data!;
        Assert.Equal(id, data.Id);
        Assert.Equal(2, data.Revision);
        Assert.Equal(1, data.BaseRevision);
        Assert.Equal(_vault.Personal.PublicId, data.ContentKeyId);
        Assert.Equal(_vault.Laptop.PublicId, data.DeviceId);
        Assert.Equal(Convert.ToBase64String([.. Enumerable.Repeat((byte)4, 64)]), data.Signature);
        Assert.Equal(SyncVault.Now, data.TrashedAt);
        Assert.Equal(9, data.Size);
        using var reader = new StreamReader(data.Content!);
        Assert.Equal("encrypted", await reader.ReadToEndAsync(Token));
    }

    [UnitFact]
    public async Task GivenAnItemDeletedPermanently_WhenItsContentIsRead_ThenItIsNotFound()
    {
        // Arrange
        var item = _vault.Delete(Guid.NewGuid());

        // Act
        var output = await Handler().HandleAsync(Query(item.PublicId), Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([ItemMessages.ItemNotFound], output.Errors);
        _storage.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenNoSuchItem_WhenItsContentIsRead_ThenItIsNotFound()
    {
        // Act
        var output = await Handler().HandleAsync(Query(Guid.NewGuid()), Token);

        // Assert
        Assert.Equal([ItemMessages.ItemNotFound], output.Errors);
    }

    [UnitFact]
    public async Task GivenAnAgentDevice_WhenItReadsAnItemOutsideItsProjects_ThenItIsRefused()
    {
        // Arrange
        var agent = _vault.Device(DeviceKind.Agent, _vault.Project);
        var personal = _vault.Store(Guid.NewGuid());
        var project = _vault.Store(Guid.NewGuid(), _vault.Project);
        Holds(project.Revision.StorageKey, "project");

        // Act
        var refused = await Handler().HandleAsync(Query(personal.PublicId, DeviceKind.Agent, agent.PublicId), Token);
        var allowed = await Handler().HandleAsync(Query(project.PublicId, DeviceKind.Agent, agent.PublicId), Token);

        // Assert
        Assert.Equal([ItemMessages.AgentDeviceCannotRead], refused.Errors);
        Assert.True(allowed.Success, string.Join("; ", allowed.Errors));
    }

    [UnitFact]
    public async Task GivenARevisionReplacedWhileItWasRead_WhenItsContentIsGone_ThenTheNewOneIsServed()
    {
        // Arrange
        var id = Guid.NewGuid();
        var item = _vault.Store(id);
        var replacedKey = item.Revision.StorageKey;
        _storage.Setup(x => x.OpenReadAsync(replacedKey, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                _vault.Store(id);
                Holds(item.Revision.StorageKey, "newer");

                return null;
            });

        // Act
        var output = await Handler().HandleAsync(Query(id), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal(2, output.Data!.Revision);
    }

    [UnitFact]
    public async Task GivenAContentMissingFromTheVolume_WhenItsContentIsRead_ThenItIsUnavailable()
    {
        // Arrange
        var item = _vault.Store(Guid.NewGuid());

        // Act
        var output = await Handler().HandleAsync(Query(item.PublicId), Token);

        // Assert
        Assert.Equal([ItemMessages.ContentUnavailable], output.Errors);
    }

    [UnitFact]
    public async Task GivenAnotherAccount_WhenItReadsAnItemsContent_ThenItIsNotFound()
    {
        // Arrange
        var item = _vault.Store(Guid.NewGuid());
        var stranger = new GetItemContentQuery { AccountId = Guid.NewGuid(), ItemId = item.PublicId };

        // Act
        var output = await Handler().HandleAsync(stranger, Token);

        // Assert
        Assert.Equal([AccountMessages.AccountNotFound], output.Errors);
    }
}
