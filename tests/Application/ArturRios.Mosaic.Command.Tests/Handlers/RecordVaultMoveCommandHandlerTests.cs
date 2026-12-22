using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mosaic.Command.Handlers;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Moving;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Handlers;

public class RecordVaultMoveCommandHandlerTests
{
    private const string NewServer = "https://mosaic.example.org";

    private readonly SignInTestBed _bed = new();
    private readonly AsyncFakeRepository<VaultMove, long> _moves = new();
    private readonly Mock<ILiveConnections> _live = new(MockBehavior.Strict);
    private readonly Account _account;
    private readonly Device _laptop;

    public RecordVaultMoveCommandHandlerTests()
    {
        _account = Account.Open(Guid.NewGuid(), SignInTestBed.Now.AddDays(-3));
        _bed.Accounts.CreateAsync(_account, Token).GetAwaiter().GetResult();
        _laptop = SignIn("Laptop");
        _bed.Envelopes.CreateAsync(new VaultEnvelope { AccountId = _account.Id, Kind = VaultEnvelopeKind.Passphrase },
            Token).GetAwaiter().GetResult();
        _live.Setup(x => x.VaultMovedAsync(It.IsAny<Guid>(), It.IsAny<VaultMoveOutput>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private Device SignIn(string name, DeviceKind kind = DeviceKind.Full)
    {
        var client = kind == DeviceKind.Agent ? DeviceClient.Cli : DeviceClient.App;
        var device = _account.SignInDevice(
            new DeviceRegistration(name, DevicePlatform.Linux, client, kind, new byte[32], new byte[32]),
            new RenewalGrant([1], SignInTestBed.Now.AddDays(30)), SignInTestBed.Now.AddDays(-1));
        _bed.Devices.CreateAsync(device, Token).GetAwaiter().GetResult();

        return device;
    }

    private RecordVaultMoveCommandHandler Handler(
        ArturRios.Data.Relational.Core.Interfaces.IAsyncRepository<VaultMove, long>? moves = null) =>
        new(_bed.Accounts, _bed.Envelopes, _bed.Devices, moves ?? _moves, _live.Object, _bed.Clock,
            _bed.Logger<RecordVaultMoveCommandHandler>());

    private RecordVaultMoveCommand Command(Device device, string? kind = "Server", string? address = NewServer) =>
        new()
        {
            AccountId = _account.PublicId,
            DeviceId = device.PublicId,
            DeviceKind = device.Kind,
            Kind = kind,
            Address = address
        };

    [UnitFact]
    public async Task GivenAVaultNotMoved_WhenAFullDeviceRecordsItsMoveToAServer_ThenTheMoveIsKeptAndTheDevicesAreTold()
    {
        // Act
        var output = await Handler().HandleAsync(Command(_laptop), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([VaultMessages.VaultMoveRecorded], output.Messages);
        var moved = output.Data!.Moved!;
        Assert.Equal("Server", moved.Kind);
        Assert.Equal(NewServer, moved.Address);
        Assert.Equal(SignInTestBed.Now, moved.MovedAt);
        Assert.Equal(_laptop.PublicId, moved.DeviceId);
        Assert.Equal("Laptop", moved.DeviceName);
        var stored = Assert.Single(_moves.Query());
        Assert.Equal(_account.Id, stored.AccountId);
        Assert.Equal(_laptop.Id, stored.DeviceId);
        _live.Verify(x => x.VaultMovedAsync(_account.PublicId, It.Is<VaultMoveOutput>(m => m.Address == NewServer),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [UnitFact]
    public async Task GivenAMoveToThisDevice_WhenItIsRecorded_ThenItHasNoAddressAndNamesTheDevice()
    {
        // Act
        var output = await Handler().HandleAsync(Command(_laptop, "Device", null), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal("Device", output.Data!.Moved!.Kind);
        Assert.Null(output.Data.Moved.Address);
        Assert.Equal("Laptop", output.Data.Moved.DeviceName);
    }

    [UnitFact]
    public async Task GivenAMoveRecorded_WhenTheSameMoveIsRecordedAgain_ThenItAnswersTheSameRecordWithoutTellingTheDevicesAgain()
    {
        // Arrange
        await Handler().HandleAsync(Command(_laptop), Token);
        _bed.Clock.Advance(TimeSpan.FromMinutes(5));

        // Act
        var output = await Handler().HandleAsync(Command(_laptop), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([VaultMessages.VaultMoveAlreadyRecorded], output.Messages);
        Assert.Equal(SignInTestBed.Now, output.Data!.Moved!.MovedAt);
        Assert.Single(_moves.Query());
        _live.Verify(x => x.VaultMovedAsync(It.IsAny<Guid>(), It.IsAny<VaultMoveOutput>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [UnitFact]
    public async Task GivenAMoveRecorded_WhenAnotherMoveIsRecorded_ThenItIsAConflictAnsweringTheMoveThatStands()
    {
        // Arrange
        await Handler().HandleAsync(Command(_laptop), Token);

        // Act
        var output = await Handler().HandleAsync(Command(_laptop, "Server", "https://other.example.org"), Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([VaultMessages.VaultMovedElsewhere], output.Errors);
        Assert.Equal(NewServer, output.Data!.Moved!.Address);
        Assert.Single(_moves.Query());
    }

    [UnitFact]
    public async Task GivenAnAgentDevice_WhenItRecordsAMove_ThenItIsRefused()
    {
        // Arrange
        var agent = SignIn("Agent", DeviceKind.Agent);

        // Act
        var output = await Handler().HandleAsync(Command(agent), Token);

        // Assert
        Assert.Equal([VaultMessages.AgentDeviceCannotMove], output.Errors);
        Assert.Empty(_moves.Query());
    }

    public static TheoryData<string?, string?> InvalidTargets() =>
        new()
        {
            { null, NewServer },
            { "server", NewServer },
            { "Phone", null },
            { "Server", "not an address" },
            { "Device", NewServer }
        };

    [UnitTheory]
    [MemberData(nameof(InvalidTargets))]
    public async Task GivenATargetTheServerDoesNotRecord_WhenTheMoveIsRecorded_ThenItIsRefused(string? kind,
        string? address)
    {
        // Act
        var output = await Handler().HandleAsync(Command(_laptop, kind, address), Token);

        // Assert
        Assert.Equal([VaultMessages.VaultMoveTargetInvalid], output.Errors);
        Assert.Empty(_moves.Query());
    }

    [UnitFact]
    public async Task GivenAnAccountWithoutAVault_WhenAMoveIsRecorded_ThenThereIsNoVaultToMove()
    {
        // Arrange
        foreach (var envelope in _bed.Envelopes.Query().ToList())
        {
            await _bed.Envelopes.DeleteAsync(envelope, Token);
        }

        // Act
        var output = await Handler().HandleAsync(Command(_laptop), Token);

        // Assert
        Assert.Equal([VaultMessages.VaultNotFound], output.Errors);
    }

    [UnitFact]
    public async Task GivenAnotherDeviceRecordedTheSameMoveMeanwhile_WhenTheRecordFailsAsADuplicate_ThenItAnswersThatRecord()
    {
        // Arrange
        var raced = VaultMove.Of(_account.Id, _laptop.Id, new Domain.Moving.VaultMoveTarget(VaultMoveKind.Server, NewServer),
            SignInTestBed.Now.AddMinutes(-1));
        var moves = new FailingCreates<VaultMove>(_moves, RelationalErrors.UniqueViolationMessage,
            onFail: () => _moves.CreateAsync(raced, Token).GetAwaiter().GetResult());

        // Act
        var output = await Handler(moves).HandleAsync(Command(_laptop), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([VaultMessages.VaultMoveAlreadyRecorded], output.Messages);
        Assert.Equal(SignInTestBed.Now.AddMinutes(-1), output.Data!.Moved!.MovedAt);
    }

    [UnitFact]
    public async Task GivenTheMoveCannotBeStored_WhenItIsRecorded_ThenItSaysToTryAgain()
    {
        // Arrange
        var moves = new FailingCreates<VaultMove>(_moves, "The database is down.");

        // Act
        var output = await Handler(moves).HandleAsync(Command(_laptop), Token);

        // Assert
        Assert.Equal([VaultMessages.VaultMoveUnavailable], output.Errors);
    }
}
