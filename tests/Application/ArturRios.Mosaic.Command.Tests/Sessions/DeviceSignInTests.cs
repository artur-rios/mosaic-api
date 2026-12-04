using ArturRios.Mosaic.Command.Sessions;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Util.Test.Attributes;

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
}
