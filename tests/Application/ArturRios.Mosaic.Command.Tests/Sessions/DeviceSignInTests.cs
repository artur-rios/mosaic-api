using ArturRios.Mosaic.Command.Sessions;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Vault;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Util.Test.Attributes;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Sessions;

public class DeviceSignInTests
{
    private readonly SignInTestBed _bed = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [UnitFact]
    public async Task GivenAUsersToken_WhenTheDeviceSignsIn_ThenItIsSignedInWithAnAccountThatHasNoVaultYet()
    {
        // Act
        var result = await _bed.DeviceSignIn().SignInUserAsync(SignInTestBed.HeimdallToken, SignInCommands.Device(), Token);

        // Assert
        Assert.Equal(DeviceSignInOutcome.SignedIn, result.Outcome);
        var account = Assert.Single(_bed.Accounts.Query());
        Assert.Equal(account.PublicId, result.Device!.AccountId);
        Assert.Equal(Assert.Single(account.Devices).PublicId, result.Device.DeviceId);
        Assert.Equal(SignInTestBed.Access, result.Device.Access);
        Assert.Equal(SignInTestBed.Renewal, result.Device.Renewal);
        Assert.False(result.Device.HasVault);
    }

    [UnitFact]
    public async Task GivenTheSameIdentityOnTwoDevices_WhenBothSignIn_ThenThereIsOneAccountWithTwoDevices()
    {
        // Arrange
        var signIn = _bed.DeviceSignIn();

        // Act
        var first = await signIn.SignInAsync(SignInTestBed.Person, SignInCommands.Device(), Token);
        var second = await signIn.SignInAsync(SignInTestBed.Person, SignInCommands.Device(x => x.Platform = "Web"), Token);

        // Assert
        Assert.Equal(first!.AccountId, second!.AccountId);
        Assert.NotEqual(first.DeviceId, second.DeviceId);
        Assert.Equal(2, Assert.Single(_bed.Accounts.Query()).Devices.Count);
    }

    [UnitFact]
    public async Task GivenAnAccountWhoseVaultWasCreated_WhenAnotherDeviceSignsIn_ThenItIsToldTheAccountHasAVault()
    {
        // Arrange
        var signIn = _bed.DeviceSignIn();
        var first = await signIn.SignInAsync(SignInTestBed.Person, SignInCommands.Device(), Token);
        var account = Assert.Single(_bed.Accounts.Query());
        await _bed.Envelopes.CreateRangeAsync(
        [
            VaultEnvelope.Of(account.Id, VaultEnvelopeKind.Passphrase, Envelope(), SignInTestBed.Now),
            VaultEnvelope.Of(account.Id, VaultEnvelopeKind.Recovery, Envelope(), SignInTestBed.Now)
        ], Token);

        // Act
        var second = await signIn.SignInAsync(SignInTestBed.Person, SignInCommands.Device(), Token);

        // Assert
        Assert.False(first!.HasVault);
        Assert.True(second!.HasVault);
    }

    [UnitFact]
    public async Task GivenAnAccountWhoseVaultTheServerDeleted_WhenAnotherDeviceSignsIn_ThenItIsToldToJoinItRatherThanCreateOne()
    {
        // Arrange
        var signIn = _bed.DeviceSignIn();
        await signIn.SignInAsync(SignInTestBed.Person, SignInCommands.Device(), Token);
        Assert.Single(_bed.Accounts.Query()).VaultDeletedAt = SignInTestBed.Now.AddDays(-1);

        // Act
        var device = await signIn.SignInAsync(SignInTestBed.Person, SignInCommands.Device(), Token);

        // Assert
        Assert.True(device!.HasVault);
    }

    [UnitFact]
    public async Task GivenAnotherAccountsVault_WhenANewIdentitySignsIn_ThenItsAccountHasNoVault()
    {
        // Arrange
        await _bed.Envelopes.CreateAsync(
            VaultEnvelope.Of(99, VaultEnvelopeKind.Passphrase, Envelope(), SignInTestBed.Now), Token);
        var signIn = _bed.DeviceSignIn();
        await signIn.SignInAsync(Guid.NewGuid(), SignInCommands.Device(), Token);

        // Act
        var device = await signIn.SignInAsync(SignInTestBed.Person, SignInCommands.Device(), Token);

        // Assert
        Assert.False(device!.HasVault);
    }

    private static WrappedVaultKey Envelope() => new(new byte[73], new byte[16], 3, 256L * 1024 * 1024);

    public static TheoryData<HeimdallTokenReading, DeviceSignInOutcome> Readings() => new()
    {
        { HeimdallTokenReading.Untrusted, DeviceSignInOutcome.Untrusted },
        { HeimdallTokenReading.OutsideScope, DeviceSignInOutcome.OutsideScope },
        { HeimdallTokenReading.Trusted(new HeimdallIdentity(SignInTestBed.Person, HeimdallRole.ScopeAdmin)), DeviceSignInOutcome.OutsideScope }
    };

    [UnitTheory]
    [MemberData(nameof(Readings))]
    public async Task GivenATokenThatIsNotAUsersOfMosaicsScope_WhenTheDeviceSignsIn_ThenNothingIsCreated(
        HeimdallTokenReading reading, DeviceSignInOutcome expected)
    {
        // Arrange
        _bed.TokenReads(reading);

        // Act
        var result = await _bed.DeviceSignIn().SignInUserAsync(SignInTestBed.HeimdallToken, SignInCommands.Device(), Token);

        // Assert
        Assert.Equal(expected, result.Outcome);
        Assert.Null(result.Device);
        _bed.NothingWasCreated();
    }

    [UnitFact]
    public async Task GivenAPersonsToken_WhenTheDeviceSignsIn_ThenTheAccountKeepsTheNameAndEmailHeimdallHolds()
    {
        // Act
        var result = await _bed.DeviceSignIn().SignInUserAsync(SignInTestBed.HeimdallToken, SignInCommands.Device(), Token);

        // Assert
        Assert.Equal(DeviceSignInOutcome.SignedIn, result.Outcome);
        var account = Assert.Single(_bed.Accounts.Query());
        Assert.Equal(SignInTestBed.Profile.Name, account.Name);
        Assert.Equal(SignInTestBed.Profile.Email, account.Email);
        Assert.True(account.EmailVerified);
        _bed.Heimdall.Verify(x => x.ReadOwnProfileAsync(SignInTestBed.HeimdallToken, HeimdallIdentityKind.Person,
            SignInTestBed.Person, It.IsAny<CancellationToken>()));
        _bed.NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenAGoogleUsersToken_WhenTheDeviceSignsIn_ThenTheGoogleUsersOwnRecordIsRead()
    {
        // Act
        await _bed.DeviceSignIn().SignInUserAsync(SignInTestBed.HeimdallToken, SignInCommands.Device(), Token,
            HeimdallIdentityKind.GoogleUser);

        // Assert
        _bed.Heimdall.Verify(x => x.ReadOwnProfileAsync(SignInTestBed.HeimdallToken, HeimdallIdentityKind.GoogleUser,
            SignInTestBed.Person, It.IsAny<CancellationToken>()));
        Assert.Equal(SignInTestBed.Profile.Email, Assert.Single(_bed.Accounts.Query()).Email);
    }

    [UnitFact]
    public async Task GivenAnAccountWithAnOldNameAndEmail_WhenTheIdentitySignsInAgain_ThenTheyAreReplacedWithHeimdallsNewOnes()
    {
        // Arrange
        var account = await ExistingAccountAsync("Ada", "ada@example.com");

        // Act
        await _bed.DeviceSignIn().SignInUserAsync(SignInTestBed.HeimdallToken, SignInCommands.Device(), Token);

        // Assert
        Assert.Equal(SignInTestBed.Profile.Name, account.Name);
        Assert.Equal(SignInTestBed.Profile.Email, account.Email);
        Assert.True(account.EmailVerified);
        Assert.Equal(2, account.Devices.Count);
    }

    public static TheoryData<string, HeimdallResult<HeimdallAnswer<HeimdallProfile>>> FailedReads() => new()
    {
        { "unavailable", HeimdallResult<HeimdallAnswer<HeimdallProfile>>.Failed(HeimdallFailure.Unavailable) },
        { "unexpected", HeimdallResult<HeimdallAnswer<HeimdallProfile>>.Failed(HeimdallFailure.UnexpectedResponse) },
        { "refused", SignInTestBed.ProfileRead(null, 403) },
        { "empty", SignInTestBed.ProfileRead(null) },
        { "too long", SignInTestBed.ProfileRead(new HeimdallProfile(new string('a', Account.MaximumNameLength + 1), "x@y.z")) }
    };

    [UnitTheory]
    [MemberData(nameof(FailedReads))]
    public async Task GivenHeimdallsRecordCannotBeRead_WhenAnIdentityWithAnAccountSignsIn_ThenItIsSignedInAndTheAccountKeepsWhatItHad(
        string failure, HeimdallResult<HeimdallAnswer<HeimdallProfile>> read)
    {
        // Arrange
        var account = await ExistingAccountAsync("Ada", "ada@example.com");
        _bed.HeimdallReadsProfile(read);

        // Act
        var result = await _bed.DeviceSignIn().SignInUserAsync(SignInTestBed.HeimdallToken, SignInCommands.Device(), Token);

        // Assert
        Assert.Equal(DeviceSignInOutcome.SignedIn, result.Outcome);
        Assert.Equal("Ada", account.Name);
        Assert.Equal("ada@example.com", account.Email);
        Assert.Contains(_bed.Logs.Entries, entry => entry.Message.Contains("name and email", StringComparison.Ordinal));
        Assert.NotEmpty(failure);
        _bed.NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenHeimdallsRecordCannotBeRead_WhenANewIdentitySignsIn_ThenItsAccountIsOpenedWithoutANameOrEmail()
    {
        // Arrange
        _bed.HeimdallReadsProfile(HeimdallResult<HeimdallAnswer<HeimdallProfile>>.Failed(HeimdallFailure.Unavailable));

        // Act
        var result = await _bed.DeviceSignIn().SignInUserAsync(SignInTestBed.HeimdallToken, SignInCommands.Device(), Token);

        // Assert
        Assert.Equal(DeviceSignInOutcome.SignedIn, result.Outcome);
        var account = Assert.Single(_bed.Accounts.Query());
        Assert.Null(account.Name);
        Assert.Null(account.Email);
    }

    [UnitFact]
    public async Task GivenAnUntrustedToken_WhenTheDeviceSignsIn_ThenHeimdallIsNotAskedForTheRecord()
    {
        // Arrange
        _bed.TokenReads(HeimdallTokenReading.Untrusted);

        // Act
        await _bed.DeviceSignIn().SignInUserAsync(SignInTestBed.HeimdallToken, SignInCommands.Device(), Token);

        // Assert
        _bed.Heimdall.Verify(x => x.ReadOwnProfileAsync(It.IsAny<string>(), It.IsAny<HeimdallIdentityKind>(),
            It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private async Task<Account> ExistingAccountAsync(string name, string email)
    {
        var signIn = _bed.DeviceSignIn();
        await signIn.SignInAsync(SignInTestBed.Person, SignInCommands.Device(), Token, new HeimdallProfile(name, email));

        return Assert.Single(_bed.Accounts.Query());
    }
}
