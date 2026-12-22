using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mosaic.Command.Handlers;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Vault;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Output;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Handlers;

public class RemoveDeviceCommandHandlerTests
{
    private const string RemovedToken = "removed-device-renewal-token-0123456789abcd";

    private static readonly DateTimeOffset s_signedInAt = SignInTestBed.Now.AddDays(-3);

    private readonly SignInTestBed _bed = new();
    private readonly AsyncFakeRepository<Device, long> _devices = new();
    private readonly AsyncFakeRepository<VaultEnvelope, long> _envelopes = new();
    private readonly Mock<ILiveConnections> _live = new(MockBehavior.Strict);
    private readonly Account _account;

    public RemoveDeviceCommandHandlerTests()
    {
        _live.Setup(x => x.SignOutDeviceAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _account = OpenAccount();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private Account OpenAccount()
    {
        var account = Account.Open(Guid.NewGuid(), s_signedInAt.AddDays(-1));
        _bed.Accounts.CreateAsync(account, Token).GetAwaiter().GetResult();

        return account;
    }

    private async Task<Device> DeviceAsync(Account account, DeviceKind kind = DeviceKind.Full, string name = "Laptop")
    {
        var key = Enumerable.Repeat((byte)5, DeviceRegistration.PublicKeyLength).ToArray();
        var client = kind == DeviceKind.Agent ? DeviceClient.Cli : DeviceClient.App;
        var device = account.SignInDevice(new DeviceRegistration(name, DevicePlatform.Linux, client, kind, key, key),
            new RenewalGrant([7, 7, 7], s_signedInAt.AddDays(30)), s_signedInAt);
        await _devices.CreateAsync(device, Token);

        return device;
    }

    private async Task VaultAsync(Account account)
    {
        var key = new WrappedVaultKey([.. Enumerable.Repeat((byte)1, 73)], [.. Enumerable.Repeat((byte)2, 16)], 3,
            256 * 1024 * 1024);
        await _envelopes.CreateAsync(VaultEnvelope.Of(account.Id, VaultEnvelopeKind.Passphrase, key, s_signedInAt),
            Token);
    }

    private RemoveDeviceCommandHandler Handler(IAsyncRepository<Device, long>? devices = null) =>
        new(devices ?? _devices, _envelopes, _live.Object, _bed.Limiter.Object, _bed.Clock,
            _bed.Logger<RemoveDeviceCommandHandler>());

    private static RemoveDeviceCommand Command(Device caller, Device removed) => new()
    {
        AccountId = caller.Account.PublicId,
        DeviceId = caller.PublicId,
        DeviceKind = caller.Kind,
        RemovedDeviceId = removed.PublicId
    };

    private void NobodyWasTold() =>
        _live.Verify(x => x.SignOutDeviceAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never);

    private static void Refused(DataOutput<RemoveDeviceCommandOutput?> output, string error)
    {
        Assert.False(output.Success);
        Assert.Equal([error], output.Errors);
    }

    private void NothingSecretWasLogged()
    {
        _bed.NothingSecretWasLogged();

        foreach (var entry in _bed.Logs.Entries)
        {
            Assert.DoesNotContain(RemovedToken, entry.ToString());
            Assert.DoesNotContain(_account.PublicId.ToString(), entry.ToString());
        }
    }

    [UnitFact]
    public async Task GivenTheVaultsContentKeys_WhenAFullDeviceIsRemoved_ThenEachKeyTheVaultKeepsIsDueWithTheVaultKey()
    {
        // Arrange: a full device could open every key the vault keeps (UC-59); a retired one is gone already.
        await VaultAsync(_account);
        var caller = await DeviceAsync(_account);
        var removed = await DeviceAsync(_account, name: "Lost phone");
        var personal = ContentKey.Of(_account.Id, new WrappedContentKey(Guid.NewGuid(), [1], ContentKeyKind.Personal));
        var project = ContentKey.Of(_account.Id, new WrappedContentKey(Guid.NewGuid(), [2], ContentKeyKind.Project));
        var retired = ContentKey.Of(_account.Id, new WrappedContentKey(Guid.NewGuid(), [3], ContentKeyKind.Project));
        retired.ReplacedAt = s_signedInAt;
        retired.Retire(s_signedInAt);
        personal.Id = 1;
        project.Id = 2;
        retired.Id = 3;
        _account.ContentKeys.AddRange([personal, project, retired]);

        // Act
        var output = await Handler().HandleAsync(Command(caller, removed), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.True(output.Data!.KeyReplacement.VaultKey);
        Assert.Equal(new[] { personal.PublicId, project.PublicId }.Order(), output.Data.KeyReplacement.ContentKeyIds);
        Assert.Equal(3, _account.PendingKeyReplacements.Count);
    }

    [UnitFact]
    public async Task GivenAnotherFullDeviceOfTheAccount_WhenRemoved_ThenItsSessionEndsItIsToldLiveAndTheVaultKeyIsDue()
    {
        // Arrange
        await VaultAsync(_account);
        var caller = await DeviceAsync(_account);
        var removed = await DeviceAsync(_account, name: "Lost phone");
        removed.KeyGrants.Add(new DeviceKeyGrant { Device = removed, Kind = DeviceKeyGrantKind.VaultKey, SealedKey = [1] });

        // Act
        var output = await Handler().HandleAsync(Command(caller, removed), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([DeviceMessages.DeviceRemoved], output.Messages);
        Assert.Equal(removed.PublicId, output.Data!.DeviceId);
        Assert.True(output.Data.KeyReplacement.VaultKey);
        Assert.Empty(output.Data.KeyReplacement.ContentKeyIds);
        Assert.Empty(output.Data.KeyReplacement.RetiringKeyIds);
        var stored = _devices.Query().Single(x => x.PublicId == removed.PublicId);
        Assert.Equal(SignInTestBed.Now, stored.Session.EndedAt);
        Assert.Empty(stored.KeyGrants);
        Assert.Null(caller.Session.EndedAt);
        _live.Verify(x => x.SignOutDeviceAsync(_account.PublicId, removed.PublicId, It.IsAny<CancellationToken>()),
            Times.Once);
        _bed.Limiter.Verify(x => x.TryAcquire(RemoveDeviceCommandHandler.RateLimitScope, _account.PublicId.ToString()),
            Times.Once);
        NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenAnAgentDeviceOfTheAccount_WhenRemoved_ThenEachOfItsProjectsKeysIsDue()
    {
        // Arrange
        await VaultAsync(_account);
        var caller = await DeviceAsync(_account);
        var agent = await DeviceAsync(_account, DeviceKind.Agent, "Claude");
        var key = new ContentKey { Id = 41, PublicId = Guid.NewGuid(), Account = _account, AccountId = _account.Id };
        agent.KeyGrants.Add(new DeviceKeyGrant
        {
            Device = agent,
            Kind = DeviceKeyGrantKind.ContentKey,
            ContentKeyId = key.Id,
            ContentKey = key,
            SealedKey = [1]
        });

        // Act
        var output = await Handler().HandleAsync(Command(caller, agent), Token);

        // Assert
        Assert.True(output.Success);
        Assert.False(output.Data!.KeyReplacement.VaultKey);
        Assert.Equal([key.PublicId], output.Data.KeyReplacement.ContentKeyIds);
        Assert.Empty(agent.KeyGrants);
    }

    [UnitFact]
    public async Task GivenAnAgentDevice_WhenItRemovesAnotherDevice_ThenItIsRefusedAndNothingChanges()
    {
        // Arrange
        var agent = await DeviceAsync(_account, DeviceKind.Agent, "Claude");
        var other = await DeviceAsync(_account);

        // Act
        var output = await Handler().HandleAsync(Command(agent, other), Token);

        // Assert
        Refused(output, DeviceMessages.AgentDeviceCannotRemove);
        Assert.Null(other.Session.EndedAt);
        NobodyWasTold();
        _bed.Limiter.Verify(x => x.TryAcquire(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [UnitFact]
    public async Task GivenTheCallingDevice_WhenItRemovesItself_ThenItIsRefusedAndItsSessionStays()
    {
        // Arrange
        var caller = await DeviceAsync(_account);

        // Act
        var output = await Handler().HandleAsync(Command(caller, caller), Token);

        // Assert
        Refused(output, DeviceMessages.CurrentDeviceCannotBeRemoved);
        Assert.Null(caller.Session.EndedAt);
        NobodyWasTold();
    }

    [UnitFact]
    public async Task GivenAnotherAccountsDevice_WhenRemoved_ThenItIsNotFoundAndItsSessionStays()
    {
        // Arrange
        var caller = await DeviceAsync(_account);
        var stranger = await DeviceAsync(OpenAccount(), name: "Someone else's");

        // Act
        var output = await Handler().HandleAsync(Command(caller, stranger), Token);

        // Assert
        Refused(output, DeviceMessages.DeviceNotFound);
        Assert.Null(stranger.Session.EndedAt);
        NobodyWasTold();
    }

    [UnitFact]
    public async Task GivenAnUnknownDevice_WhenRemoved_ThenItIsNotFound()
    {
        // Arrange
        var caller = await DeviceAsync(_account);
        var command = Command(caller, caller);
        command.RemovedDeviceId = Guid.NewGuid();

        // Act
        var output = await Handler().HandleAsync(command, Token);

        // Assert
        Refused(output, DeviceMessages.DeviceNotFound);
    }

    [UnitFact]
    public async Task GivenADeviceAlreadyRemoved_WhenRemovedAgain_ThenItReadsAsRemovedAndNothingChangesOrIsSentAgain()
    {
        // Arrange
        await VaultAsync(_account);
        var caller = await DeviceAsync(_account);
        var removed = await DeviceAsync(_account, name: "Lost phone");
        Assert.True((await Handler().HandleAsync(Command(caller, removed), Token)).Success);
        _live.Invocations.Clear();

        // Act
        _bed.Clock.Advance(TimeSpan.FromHours(1));
        var output = await Handler().HandleAsync(Command(caller, removed), Token);

        // Assert
        Assert.True(output.Success);
        Assert.Equal([DeviceMessages.DeviceRemoved], output.Messages);
        Assert.True(output.Data!.KeyReplacement.VaultKey);
        Assert.Equal(SignInTestBed.Now, removed.Session.EndedAt);
        Assert.Single(_account.PendingKeyReplacements);
        NobodyWasTold();
    }

    [UnitFact]
    public async Task GivenTheAccountSpentItsBudget_WhenADeviceIsRemoved_ThenItIs429AndNothingChanges()
    {
        // Arrange
        var caller = await DeviceAsync(_account);
        var other = await DeviceAsync(_account);
        _bed.Limiter.Setup(x => x.TryAcquire(RemoveDeviceCommandHandler.RateLimitScope, It.IsAny<string>()))
            .Returns(false);

        // Act
        var output = await Handler().HandleAsync(Command(caller, other), Token);

        // Assert
        Refused(output, IdentityMessages.TooManyAttempts);
        Assert.Equal(TimeSpan.FromMinutes(5), Assert.IsAssignableFrom<IRateLimitedOutput>(output).RetryAfter);
        Assert.Null(other.Session.EndedAt);
        NobodyWasTold();
    }

    [UnitTheory]
    [InlineData(RelationalErrors.ConcurrencyMessage)]
    [InlineData(RelationalErrors.UniqueViolationMessage)]
    public async Task GivenAnotherWriteSavedFirst_WhenTheDeviceIsRemoved_ThenItIsReadAgainAndRemoved(string error)
    {
        // Arrange: a renewal, or another device's removal, saved between the read and the write.
        await VaultAsync(_account);
        var caller = await DeviceAsync(_account);
        var removed = await DeviceAsync(_account, name: "Lost phone");
        var flaky = new FlakyUpdates<Device>(_devices, error, 1, () =>
        {
            // What the database still holds once the refused write is discarded.
            removed.Session.EndedAt = null;
            removed.Account.PendingKeyReplacements.Clear();
        });

        // Act
        var output = await Handler(flaky).HandleAsync(Command(caller, removed), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal(2, flaky.Updates);
        Assert.NotNull(removed.Session.EndedAt);
        _live.Verify(x => x.SignOutDeviceAsync(_account.PublicId, removed.PublicId, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [UnitFact]
    public async Task GivenTheDeviceKeepsChanging_WhenItIsRemoved_ThenItGivesUpAs503AndNobodyIsTold()
    {
        // Arrange
        var caller = await DeviceAsync(_account);
        var removed = await DeviceAsync(_account);
        var flaky = new FlakyUpdates<Device>(_devices, RelationalErrors.ConcurrencyMessage, int.MaxValue,
            () => removed.Session.EndedAt = null);

        // Act
        var output = await Handler(flaky).HandleAsync(Command(caller, removed), Token);

        // Assert
        Refused(output, DeviceMessages.RemovalUnavailable);
        Assert.Equal(RemoveDeviceCommandHandler.SaveAttempts, flaky.Updates);
        NobodyWasTold();
    }

    [UnitFact]
    public async Task GivenTheDatabaseFails_WhenADeviceIsRemoved_ThenItIs503AndNobodyIsTold()
    {
        // Arrange
        var caller = await DeviceAsync(_account);
        var removed = await DeviceAsync(_account);
        var failing = new FlakyUpdates<Device>(_devices, "The database is down.", int.MaxValue);

        // Act
        var output = await Handler(failing).HandleAsync(Command(caller, removed), Token);

        // Assert
        Refused(output, DeviceMessages.RemovalUnavailable);
        Assert.Equal(1, failing.Updates);
        NobodyWasTold();
    }
}
