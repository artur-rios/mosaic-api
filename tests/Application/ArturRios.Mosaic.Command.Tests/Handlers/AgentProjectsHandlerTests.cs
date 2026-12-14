using ArturRios.Mosaic.Command.Handlers;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Vault;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Util.Test.Attributes;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Handlers;

/// <summary>
///     Changing an agent device's projects (UC-60): giving it a project's key without the replacement's claim, and taking a
///     project from it, which records the key as due; neither while another device replaces the keys.
/// </summary>
public class AgentProjectsHandlerTests
{
    private readonly KeyReplacementTestBed _bed = new();
    private readonly ContentKey _other;

    public AgentProjectsHandlerTests()
    {
        _other = ContentKey.Of(_bed.Account.Id,
            new WrappedContentKey(Guid.NewGuid(), [.. Enumerable.Repeat((byte)11, 73)], ContentKeyKind.Project));
        _bed.ContentKeys.CreateAsync(_other).GetAwaiter().GetResult();
        // Only the agent's removal is in play here: no full device's removal left the vault key due.
        foreach (var due in _bed.Pending.Query().ToList())
        {
            _bed.Pending.DeleteAsync(due).GetAwaiter().GetResult();
        }
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private SealKeysCommandHandler SealHandler() => new(_bed.Bed.Devices, _bed.Claims, _bed.ContentKeys, _bed.Envelopes,
        _bed.Grants, _bed.UnitOfWork, _bed.Live.Object, _bed.Bed.Clock, _bed.Bed.Logger<SealKeysCommandHandler>());

    private TakeProjectCommandHandler TakeHandler() => new(_bed.Bed.Devices, _bed.Claims, _bed.ContentKeys,
        _bed.Envelopes, _bed.Grants, _bed.Pending, _bed.UnitOfWork, _bed.Live.Object, _bed.Bed.Clock,
        _bed.Bed.Logger<TakeProjectCommandHandler>());

    private SealKeysCommand Give(Device target, ContentKey key, DeviceKind kind = DeviceKind.Full) => new()
    {
        AccountId = _bed.Account.PublicId,
        DeviceId = _bed.Caller.PublicId,
        DeviceKind = kind,
        TargetDeviceId = target.PublicId,
        Keys = [KeyReplacementTestBed.Seal(target, key.PublicId, 71)]
    };

    private TakeProjectCommand Take(Device target, ContentKey key, DeviceKind kind = DeviceKind.Full) => new()
    {
        AccountId = _bed.Account.PublicId,
        DeviceId = _bed.Caller.PublicId,
        DeviceKind = kind,
        TargetDeviceId = target.PublicId,
        KeyId = key.PublicId.ToString()
    };

    private async Task<Device> OtherFullDeviceAsync()
    {
        var key = new byte[Domain.Accounts.DeviceRegistration.PublicKeyLength];
        var device = _bed.Account.SignInDevice(new Domain.Accounts.DeviceRegistration("Desktop", DevicePlatform.Linux,
                DeviceClient.App, DeviceKind.Full, key, key),
            new Domain.Accounts.RenewalGrant([1], SignInTestBed.Now.AddDays(30)), SignInTestBed.Now);
        await _bed.Bed.Devices.CreateAsync(device, Token);

        return device;
    }

    private async Task GiveOtherAsync()
    {
        var output = await SealHandler().HandleAsync(Give(_bed.Agent, _other), Token);
        Assert.True(output.Success, string.Join("; ", output.Errors));
        _bed.Live.Invocations.Clear();
    }

    [UnitFact]
    public async Task GivenNoClaim_WhenAFullDeviceGivesAnAgentDeviceAProject_ThenItHoldsItsKeyAndDevicesAreTold()
    {
        // Act
        var output = await SealHandler().HandleAsync(Give(_bed.Agent, _other), Token);

        // Assert: no claim was needed, and none is left behind.
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([DeviceMessages.ProjectsAdded], output.Messages);
        var grant = Assert.Single(_bed.Grants.Query(), x => x.DeviceId == _bed.Agent.Id && x.ContentKeyId == _other.Id);
        Assert.Equal(KeyReplacementTestBed.Sealed(71), grant.SealedKey);
        Assert.Empty(_bed.Claims.Query());
        _bed.Live.Verify(x => x.KeysChangedAsync(_bed.Account.PublicId, 1, It.IsAny<CancellationToken>()), Times.Once);
    }

    [UnitTheory]
    [InlineData("personal", VaultMessages.SealedKeysInvalid)]
    [InlineData("replaced", VaultMessages.SealedKeysInvalid)]
    [InlineData("full-device", DeviceMessages.FullDeviceHasNoProjects)]
    [InlineData("removed-device", DeviceMessages.DeviceNotFound)]
    [InlineData("unknown-device", DeviceMessages.DeviceNotFound)]
    [InlineData("agent-caller", VaultMessages.AgentDeviceCannotReplaceKeys)]
    [InlineData("held-elsewhere", VaultMessages.KeyReplacementHeldElsewhere)]
    public async Task GivenAProjectThatMayNotBeGiven_WhenItIsGiven_ThenItIsRefusedAndNothingIsSealed(string which,
        string error)
    {
        // Arrange
        if (which == "replaced")
        {
            _other.ReplacedAt = SignInTestBed.Now;
        }

        if (which == "held-elsewhere")
        {
            await _bed.ClaimAsync(await OtherFullDeviceAsync());
        }

        var command = Give(which switch
        {
            "full-device" => _bed.Caller,
            "removed-device" => _bed.Removed,
            _ => _bed.Agent
        }, which == "personal" ? _bed.Personal : _other, which == "agent-caller" ? DeviceKind.Agent : DeviceKind.Full);

        if (which == "unknown-device")
        {
            command.TargetDeviceId = Guid.NewGuid();
        }

        var grants = _bed.Grants.Query().Count();

        // Act
        var output = await SealHandler().HandleAsync(command, Token);

        // Assert
        Assert.Equal([error], output.Errors);
        Assert.Equal(grants, _bed.Grants.Query().Count());
        _bed.Live.Verify(x => x.KeysChangedAsync(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [UnitFact]
    public async Task GivenItsOwnClaim_WhenTheReplacingDeviceGivesAProject_ThenItStaysClaimedByIt()
    {
        // Arrange
        await _bed.ClaimAsync();

        // Act
        var output = await SealHandler().HandleAsync(Give(_bed.Agent, _other), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal(_bed.Caller.Id, Assert.Single(_bed.Claims.Query()).DeviceId);
    }

    [UnitFact]
    public async Task GivenAnAgentDeviceWithTwoProjects_WhenAFullDeviceTakesOne_ThenItsGrantGoesTheKeyIsDueAndDevicesAreTold()
    {
        // Arrange
        await GiveOtherAsync();

        // Act
        var output = await TakeHandler().HandleAsync(Take(_bed.Agent, _bed.Project), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([DeviceMessages.ProjectTakenAway], output.Messages);
        Assert.True(output.Data!.Removed);
        Assert.Equal(_bed.Agent.PublicId, output.Data.DeviceId);
        Assert.Equal(_bed.Project.PublicId, output.Data.KeyId);
        Assert.DoesNotContain(_bed.Grants.Query(), x => x.DeviceId == _bed.Agent.Id && x.ContentKeyId == _bed.Project.Id);
        Assert.Contains(_bed.Grants.Query(), x => x.DeviceId == _bed.Agent.Id && x.ContentKeyId == _other.Id);
        var due = Assert.Single(_bed.Pending.Query());
        Assert.Equal(_bed.Project.Id, due.ContentKeyId);
        Assert.Equal(SignInTestBed.Now, due.DueSince);
        Assert.Empty(_bed.Claims.Query());
        _bed.Live.Verify(x => x.KeysChangedAsync(_bed.Account.PublicId, 1, It.IsAny<CancellationToken>()), Times.Once);
    }

    [UnitFact]
    public async Task GivenAProjectTakenAlready_WhenItIsTakenAgain_ThenItAnswersSoAndNothingChanges()
    {
        // Arrange
        await GiveOtherAsync();
        await TakeHandler().HandleAsync(Take(_bed.Agent, _bed.Project), Token);
        _bed.Live.Invocations.Clear();

        // Act
        var output = await TakeHandler().HandleAsync(Take(_bed.Agent, _bed.Project), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([DeviceMessages.ProjectAlreadyTakenAway], output.Messages);
        Assert.False(output.Data!.Removed);
        Assert.Single(_bed.Pending.Query());
        _bed.Live.Verify(x => x.KeysChangedAsync(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [UnitTheory]
    [InlineData("last-project", DeviceMessages.AgentLastProject)]
    [InlineData("replaced", DeviceMessages.ProjectKeyReplaced)]
    [InlineData("full-device", DeviceMessages.FullDeviceHasNoProjects)]
    [InlineData("removed-device", DeviceMessages.DeviceNotFound)]
    [InlineData("unknown-key", VaultMessages.ContentKeyNotFound)]
    [InlineData("agent-caller", DeviceMessages.AgentDeviceCannotChangeProjects)]
    [InlineData("held-elsewhere", VaultMessages.KeyReplacementHeldElsewhere)]
    public async Task GivenAProjectThatMayNotBeTaken_WhenItIsTaken_ThenItIsRefusedAndNothingChanges(string which,
        string error)
    {
        // Arrange
        if (which != "last-project")
        {
            await GiveOtherAsync();
        }

        if (which == "replaced")
        {
            _bed.Project.ReplacedAt = SignInTestBed.Now;
        }

        if (which == "held-elsewhere")
        {
            await _bed.ClaimAsync(await OtherFullDeviceAsync());
        }

        var command = Take(which switch
        {
            "full-device" => _bed.Caller,
            "removed-device" => _bed.Removed,
            _ => _bed.Agent
        }, _bed.Project, which == "agent-caller" ? DeviceKind.Agent : DeviceKind.Full);

        if (which == "unknown-key")
        {
            command.KeyId = Guid.NewGuid().ToString();
        }

        var grants = _bed.Grants.Query().Count();

        // Act
        var output = await TakeHandler().HandleAsync(command, Token);

        // Assert
        Assert.Equal([error], output.Errors);
        Assert.Equal(grants, _bed.Grants.Query().Count());
        Assert.Empty(_bed.Pending.Query());
    }

    [UnitFact]
    public async Task GivenTheGrantCannotBeDeleted_WhenAProjectIsTaken_ThenItRollsBackAndNoClaimStays()
    {
        // Arrange
        await GiveOtherAsync();
        var handler = new TakeProjectCommandHandler(_bed.Bed.Devices, _bed.Claims, _bed.ContentKeys, _bed.Envelopes,
            new FailingDeletes<DeviceKeyGrant>(_bed.Grants, "The database is down."), _bed.Pending, _bed.UnitOfWork,
            _bed.Live.Object, _bed.Bed.Clock, _bed.Bed.Logger<TakeProjectCommandHandler>());

        // Act
        var output = await handler.HandleAsync(Take(_bed.Agent, _bed.Project), Token);

        // Assert
        Assert.Equal([DeviceMessages.ProjectsUnavailable], output.Errors);
        Assert.True(_bed.UnitOfWork.RolledBack);
    }
}
