using ArturRios.Mosaic.Command.Handlers;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Sync;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Util.Test.Attributes;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Handlers;

/// <summary>The key replacement's other steps (UC-59): its claim, sealing keys to one device, and retiring a key.</summary>
public class KeyReplacementStepHandlerTests
{
    private static readonly Guid s_personalSuccessor = Guid.Parse("0b6f1d2e-3c4a-4b5d-8e6f-7a8b9c0d1e2f");
    private static readonly Guid s_projectSuccessor = Guid.Parse("1c7a2e3f-4d5b-4c6e-9f7a-8b9c0d1e2f3a");

    private readonly KeyReplacementTestBed _bed = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ClaimKeyReplacementCommandHandler ClaimHandler() => new(_bed.Bed.Devices, _bed.Claims, _bed.Bed.Clock,
        _bed.Bed.Logger<ClaimKeyReplacementCommandHandler>());

    private SealKeysCommandHandler SealHandler() => new(_bed.Bed.Devices, _bed.Claims, _bed.ContentKeys, _bed.Envelopes,
        _bed.Grants, _bed.UnitOfWork, _bed.Live.Object, _bed.Bed.Clock, _bed.Bed.Logger<SealKeysCommandHandler>());

    private RetireContentKeyCommandHandler RetireHandler() => new(_bed.Bed.Devices, _bed.Claims, _bed.ContentKeys,
        _bed.Items, _bed.Grants, _bed.Pending, _bed.UnitOfWork, _bed.Bed.Clock,
        _bed.Bed.Logger<RetireContentKeyCommandHandler>());

    private ClaimKeyReplacementCommand Claim(Device device, bool release = false) => new()
    {
        AccountId = _bed.Account.PublicId,
        DeviceId = device.PublicId,
        DeviceKind = device.Kind,
        Release = release
    };

    private RetireContentKeyCommand Retire(ContentKey key) => new()
    {
        AccountId = _bed.Account.PublicId,
        DeviceId = _bed.Caller.PublicId,
        Id = key.PublicId.ToString()
    };

    private async Task ReplaceAsync()
    {
        await _bed.ClaimAsync();
        var output = await new ReplaceVaultKeyCommandHandler(_bed.Bed.Devices, _bed.Claims, _bed.Envelopes,
                _bed.ContentKeys, _bed.Grants, _bed.Pending, _bed.UnitOfWork, _bed.Live.Object, _bed.Bed.Clock,
                _bed.Bed.Logger<ReplaceVaultKeyCommandHandler>())
            .HandleAsync(_bed.Replacement(s_personalSuccessor, s_projectSuccessor), Token);
        Assert.True(output.Success, string.Join("; ", output.Errors));
    }

    private async Task<Item> ItemAsync(ContentKey key, DateTimeOffset? deletedAt = null)
    {
        var stored = _bed.Account.StoreRevision(null,
            new NewRevision(Guid.NewGuid(), null, key, _bed.Caller,
                [.. Enumerable.Repeat((byte)4, NewRevision.SignatureLength)], "items/x", 10, null), SignInTestBed.Now);
        stored.Item.DeletedAt = deletedAt;
        await _bed.Items.CreateAsync(stored.Item, Token);

        return stored.Item;
    }

    [UnitFact]
    public async Task GivenNoClaim_WhenAFullDeviceClaimsTheReplacement_ThenItHoldsItAndEveryDeviceCanSeeWhoDoes()
    {
        // Act
        var output = await ClaimHandler().HandleAsync(Claim(_bed.Caller), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([VaultMessages.KeyReplacementClaimed], output.Messages);
        Assert.Equal(_bed.Caller.PublicId, output.Data!.DeviceId);
        Assert.Equal("Laptop", output.Data.DeviceName);
        Assert.Equal(SignInTestBed.Now + KeyReplacementClaim.Lifetime, output.Data.ExpiresAt);
        Assert.Equal(_bed.Caller.Id, Assert.Single(_bed.Claims.Query()).DeviceId);
    }

    [UnitFact]
    public async Task GivenAnotherFullDeviceHoldingTheClaim_WhenThisOneClaimsIt_ThenItIsRefusedWithTheHolder()
    {
        // Arrange: two full devices both found the keys due.
        var other = _bed.Account.Devices.Single(x => x.Name == "Laptop");
        await ClaimHandler().HandleAsync(Claim(other), Token);
        var second = _bed.Account.SignInDevice(new Domain.Accounts.DeviceRegistration("Desktop", DevicePlatform.Linux,
                DeviceClient.App, DeviceKind.Full, new byte[32], new byte[32]),
            new Domain.Accounts.RenewalGrant([1], SignInTestBed.Now.AddDays(30)), SignInTestBed.Now);
        await _bed.Bed.Devices.CreateAsync(second, Token);

        // Act
        var output = await ClaimHandler().HandleAsync(Claim(second), Token);

        // Assert
        Assert.Equal([VaultMessages.KeyReplacementHeldElsewhere], output.Errors);
        Assert.Equal(other.PublicId, output.Data!.DeviceId);
        Assert.Equal(other.Id, Assert.Single(_bed.Claims.Query()).DeviceId);
    }

    [UnitFact]
    public async Task GivenItsClaim_WhenTheDeviceReleasesIt_ThenNoDeviceHoldsIt()
    {
        // Arrange
        await ClaimHandler().HandleAsync(Claim(_bed.Caller), Token);

        // Act
        var output = await ClaimHandler().HandleAsync(Claim(_bed.Caller, release: true), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Empty(_bed.Claims.Query());
    }

    [UnitTheory]
    [InlineData("agent")]
    [InlineData("removed")]
    public async Task GivenADeviceThatMayNotReplaceKeys_WhenItClaimsTheReplacement_ThenItIsRefused(string which)
    {
        // Act
        var output = await ClaimHandler().HandleAsync(Claim(which == "agent" ? _bed.Agent : _bed.Removed), Token);

        // Assert
        Assert.Equal(
            [which == "agent" ? VaultMessages.AgentDeviceCannotReplaceKeys : AccountMessages.AccountNotFound],
            output.Errors);
        Assert.Empty(_bed.Claims.Query());
    }

    [UnitFact]
    public async Task GivenASuccessorOfAKeyTheAgentHeld_WhenItIsSealedToTheAgent_ThenTheAgentHoldsItAndDevicesAreTold()
    {
        // Arrange
        await ReplaceAsync();
        _bed.Live.Invocations.Clear();
        var command = new SealKeysCommand
        {
            AccountId = _bed.Account.PublicId,
            DeviceId = _bed.Caller.PublicId,
            TargetDeviceId = _bed.Agent.PublicId,
            Keys = [KeyReplacementTestBed.Seal(_bed.Agent, s_projectSuccessor, 61)]
        };

        // Act
        var output = await SealHandler().HandleAsync(command, Token);

        // Assert: sealed again, with the bytes sent.
        Assert.True(output.Success, string.Join("; ", output.Errors));
        var successor = _bed.ContentKeys.Query().Single(x => x.PublicId == s_projectSuccessor);
        var grant = Assert.Single(_bed.Grants.Query(), x => x.DeviceId == _bed.Agent.Id && x.ContentKeyId == successor.Id);
        Assert.Equal(KeyReplacementTestBed.Sealed(61), grant.SealedKey);
        _bed.Live.Verify(x => x.KeysChangedAsync(_bed.Account.PublicId, 2, It.IsAny<CancellationToken>()), Times.Once);
    }

    [UnitTheory]
    [InlineData("removed", DeviceMessages.DeviceNotFound)]
    [InlineData("other-account", DeviceMessages.DeviceNotFound)]
    [InlineData("personal-to-agent", VaultMessages.SealedKeysInvalid)]
    [InlineData("vault-key-to-agent", VaultMessages.SealedKeysInvalid)]
    [InlineData("no-claim", VaultMessages.KeyReplacementNotClaimed)]
    public async Task GivenAKeyOrADeviceThatDoesNotFit_WhenKeysAreSealed_ThenItIsRefusedAndNothingIsSealed(string which,
        string error)
    {
        // Arrange
        await ReplaceAsync();
        var grants = _bed.Grants.Query().Count();
        if (which == "no-claim")
        {
            await _bed.Claims.DeleteAsync(_bed.Claims.Query().Single(), Token);
        }

        var target = which switch
        {
            "removed" => _bed.Removed.PublicId,
            "other-account" => Guid.NewGuid(),
            _ => _bed.Agent.PublicId
        };
        Guid? key = which switch
        {
            "personal-to-agent" => s_personalSuccessor,
            "vault-key-to-agent" => null,
            _ => s_projectSuccessor
        };
        var command = new SealKeysCommand
        {
            AccountId = _bed.Account.PublicId,
            DeviceId = _bed.Caller.PublicId,
            TargetDeviceId = target,
            Keys = [new SealedKeyInput { ContentKeyId = key?.ToString(), SealedKey = Convert.ToBase64String(KeyReplacementTestBed.Sealed(62)) }]
        };

        // Act
        var output = await SealHandler().HandleAsync(command, Token);

        // Assert
        Assert.Equal([error], output.Errors);
        Assert.Equal(grants, _bed.Grants.Query().Count());
    }

    [UnitFact]
    public async Task GivenAReplacedKeyNoItemKeptUses_WhenItIsRetired_ThenItsBytesTheGrantsOfItAndItsDueRecordAreGone()
    {
        // Arrange: an item deleted for good still names it in its tombstone.
        await ReplaceAsync();
        await ItemAsync(_bed.Project, deletedAt: SignInTestBed.Now);

        // Act
        var output = await RetireHandler().HandleAsync(Retire(_bed.Project), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.True(output.Data!.Retired);
        Assert.Equal(SignInTestBed.Now, _bed.Project.RetiredAt);
        Assert.Empty(_bed.Project.WrappedKey);
        Assert.DoesNotContain(_bed.Grants.Query(), x => x.ContentKeyId == _bed.Project.Id);
        Assert.DoesNotContain(_bed.Pending.Query(), x => x.ContentKeyId == _bed.Project.Id);
        Assert.Contains(_bed.Pending.Query(), x => x.ContentKeyId == _bed.Personal.Id);
    }

    [UnitTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenAnItemKeptThatIsStillEncryptedWithTheKey_WhenItIsRetired_ThenItIsInUseAndStays(bool trashed)
    {
        // Arrange: an item in the Trash, a history entry, a comment or a conflict copy is an item kept like any other.
        await ReplaceAsync();
        var item = await ItemAsync(_bed.Personal);
        item.TrashedAt = trashed ? SignInTestBed.Now : null;

        // Act
        var output = await RetireHandler().HandleAsync(Retire(_bed.Personal), Token);

        // Assert
        Assert.Equal([VaultMessages.ContentKeyInUse], output.Errors);
        Assert.True(_bed.Personal.IsLive);
        Assert.NotEmpty(_bed.Personal.WrappedKey);
    }

    [UnitFact]
    public async Task GivenAKeyWithoutASuccessor_WhenItIsRetired_ThenItIsNotReplaced()
    {
        // Arrange
        await _bed.ClaimAsync();

        // Act
        var output = await RetireHandler().HandleAsync(Retire(_bed.Project), Token);

        // Assert
        Assert.Equal([VaultMessages.ContentKeyNotReplaced], output.Errors);
        Assert.True(_bed.Project.IsCurrent);
    }

    [UnitFact]
    public async Task GivenAKeyRetiredBefore_WhenItIsRetiredAgain_ThenItAnswersRetiredAndChangesNothing()
    {
        // Arrange
        await ReplaceAsync();
        await RetireHandler().HandleAsync(Retire(_bed.Project), Token);

        // Act
        var output = await RetireHandler().HandleAsync(Retire(_bed.Project), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.False(output.Data!.Retired);
    }

    [UnitTheory]
    [InlineData("unknown", VaultMessages.ContentKeyNotFound)]
    [InlineData("no-claim", VaultMessages.KeyReplacementNotClaimed)]
    public async Task GivenNoSuchKeyOrNoClaim_WhenAKeyIsRetired_ThenItIsRefused(string which, string error)
    {
        // Arrange
        await ReplaceAsync();
        if (which == "no-claim")
        {
            _bed.Bed.Clock.Advance(KeyReplacementClaim.Lifetime);
        }

        var command = Retire(_bed.Project);
        command.Id = which == "unknown" ? Guid.NewGuid().ToString() : command.Id;

        // Act
        var output = await RetireHandler().HandleAsync(command, Token);

        // Assert
        Assert.Equal([error], output.Errors);
        Assert.True(_bed.Project.IsLive);
    }
}
