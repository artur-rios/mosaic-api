using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Moving;
using ArturRios.Mosaic.Query.Handlers;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;

namespace ArturRios.Mosaic.Query.Tests.Handlers;

public class GetVaultMoveQueryHandlerTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

    private readonly AsyncFakeRepository<VaultMove, long> _moves = new();

    private GetVaultMoveQueryHandler Handler() => new(_moves);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<Account> MovedAsync(VaultMoveTarget target, string deviceName)
    {
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-1));
        var device = new Device { Id = 2, PublicId = Guid.NewGuid(), Name = deviceName, Account = account };
        var move = VaultMove.Of(account.Id, device.Id, target, s_now);
        move.Account = account;
        move.Device = device;
        await _moves.CreateAsync(move, Token);

        return account;
    }

    [UnitFact]
    public async Task GivenAVaultMovedToAServer_WhenADeviceAsks_ThenItIsToldWhereByWhichDeviceAndWhen()
    {
        // Arrange
        var account = await MovedAsync(new VaultMoveTarget(VaultMoveKind.Server, "https://mosaic.example.org"),
            "Laptop");

        // Act
        var output = await Handler().HandleAsync(new GetVaultMoveQuery { AccountId = account.PublicId }, Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([VaultMessages.VaultMoveRead], output.Messages);
        var moved = output.Data!.Moved!;
        Assert.Equal("Server", moved.Kind);
        Assert.Equal("https://mosaic.example.org", moved.Address);
        Assert.Equal("Laptop", moved.DeviceName);
        Assert.Equal(s_now, moved.MovedAt);
    }

    [UnitFact]
    public async Task GivenAnotherAccountsVaultMoved_WhenThisAccountsDeviceAsks_ThenItsVaultWasNotMoved()
    {
        // Arrange
        await MovedAsync(new VaultMoveTarget(VaultMoveKind.Device, null), "Phone");

        // Act
        var output = await Handler().HandleAsync(new GetVaultMoveQuery { AccountId = Guid.NewGuid() }, Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([VaultMessages.VaultNotMoved], output.Errors);
    }
}
