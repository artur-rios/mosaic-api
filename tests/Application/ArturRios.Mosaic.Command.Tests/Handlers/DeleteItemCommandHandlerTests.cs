using ArturRios.Mosaic.Command.Handlers;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Util.Test.Attributes;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Handlers;

public class DeleteItemCommandHandlerTests
{
    private static readonly Guid s_account = Guid.Parse("1c2d3e4f-5a6b-4c7d-8e9f-0a1b2c3d4e5f");
    private static readonly Guid s_device = Guid.Parse("2d3e4f5a-6b7c-4d8e-9f0a-1b2c3d4e5f6a");
    private static readonly Guid s_item = Guid.Parse("3e4f5a6b-7c8d-4e9f-8a1b-2c3d4e5f6a7b");

    private readonly SignInTestBed _bed = new();
    private readonly Mock<IItemDeleter> _deleter = new(MockBehavior.Strict);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private DeleteItemCommandHandler Handler() => new(_deleter.Object, _bed.Logger<DeleteItemCommandHandler>());

    private static DeleteItemCommand Command(DeviceKind kind = DeviceKind.Full) => new()
    {
        AccountId = s_account,
        DeviceId = s_device,
        DeviceKind = kind,
        ItemId = s_item
    };

    private void Answers(ItemDeletion deletion) =>
        _deleter.Setup(x => x.DeleteAsync(new ItemDeletionRequest(s_account, s_item, s_device, null),
            It.IsAny<CancellationToken>())).ReturnsAsync(deletion);

    [UnitFact]
    public async Task GivenAFullDevice_WhenItDeletesAnItemInTheTrash_ThenItIsDeletedWithTheNumberOfItsDeletion()
    {
        // Arrange
        Answers(new ItemDeletion(ItemDeletionOutcome.Deleted, 7));

        // Act
        var output = await Handler().HandleAsync(Command(), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([ItemMessages.ItemDeletedPermanently], output.Messages);
        Assert.Equal(s_item, output.Data!.Id);
        Assert.Equal(7, output.Data.Revision);
    }

    [UnitFact]
    public async Task GivenAnAgentDevice_WhenItDeletesAnItem_ThenItIsRefusedAndNothingIsAsked()
    {
        // Act
        var output = await Handler().HandleAsync(Command(DeviceKind.Agent), Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([ItemMessages.AgentDeviceCannotDelete], output.Errors);
        Assert.Equal(s_item, output.Data!.Id);
        _deleter.VerifyNoOtherCalls();
    }

    [UnitTheory]
    [InlineData(ItemDeletionOutcome.NotFound, null, ItemMessages.ItemNotFound)]
    [InlineData(ItemDeletionOutcome.NotInTrash, 4L, ItemMessages.ItemNotInTrash)]
    [InlineData(ItemDeletionOutcome.Unavailable, null, ItemMessages.DeletionUnavailable)]
    public async Task GivenADeletionThatDoesNotHappen_WhenAsked_ThenItIsRefusedSayingWhy(ItemDeletionOutcome outcome,
        long? revision, string error)
    {
        // Arrange
        Answers(new ItemDeletion(outcome, revision));

        // Act
        var output = await Handler().HandleAsync(Command(), Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([error], output.Errors);
        Assert.Equal(s_item, output.Data!.Id);
        Assert.Null(output.Data.Revision);
        Assert.Equal(revision, output.Data.CurrentRevision);
    }

    [UnitFact]
    public async Task GivenNoItemIdentifier_WhenAsked_ThenItIsNamedAndNothingIsAsked()
    {
        // Arrange
        var command = Command();
        command.ItemId = Guid.Empty;

        // Act
        var output = await Handler().HandleAsync(command, Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([ItemMessages.ItemIdRequired], output.Errors);
        _deleter.VerifyNoOtherCalls();
    }
}
