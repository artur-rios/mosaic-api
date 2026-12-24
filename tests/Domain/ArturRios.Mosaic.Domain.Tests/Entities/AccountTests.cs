using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Domain.Tests.Entities;

public class AccountTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid s_identity = Guid.Parse("3f0b6f8e-1d1c-4c55-9a51-7d0c2f3b9a10");

    private static byte[] Key(byte fill) => [.. Enumerable.Repeat(fill, DeviceRegistration.PublicKeyLength)];

    private static DeviceRegistration Registration(string name = "Linux", DevicePlatform platform = DevicePlatform.Linux,
        DeviceClient client = DeviceClient.App, DeviceKind kind = DeviceKind.Full, byte[]? encryption = null,
        byte[]? signing = null) =>
        new(name, platform, client, kind, encryption ?? Key(1), signing ?? Key(2));

    private static RenewalGrant Grant() => new([9, 9, 9], s_now.AddDays(30));

    [UnitFact]
    public void GivenAHeimdallIdentity_WhenAnAccountIsOpened_ThenItIsLinkedToItAndStartsEmpty()
    {
        // Act
        var account = Account.Open(s_identity, s_now);

        // Assert
        Assert.NotEqual(Guid.Empty, account.PublicId);
        Assert.Equal(s_identity, account.HeimdallIdentityId);
        Assert.Equal(1, account.NextRevision);
        Assert.Equal(0, account.StoredBytes);
        Assert.Null(account.VaultDeletesAt);
        Assert.Equal(s_now, account.CreatedAt);
        Assert.Empty(account.Devices);
    }

    [UnitFact]
    public void GivenTwoAccounts_WhenOpened_ThenTheirPublicIdsDiffer()
    {
        // Act
        var first = Account.Open(s_identity, s_now);
        var second = Account.Open(s_identity, s_now);

        // Assert
        Assert.NotEqual(first.PublicId, second.PublicId);
    }

    [UnitFact]
    public void GivenAnAccount_WhenADeviceSignsIn_ThenTheDeviceIsRecordedWithItsKeysAndASession()
    {
        // Arrange
        var account = Account.Open(s_identity, s_now);
        var grant = Grant();

        // Act
        var device = account.SignInDevice(Registration(name: "  My laptop  "), grant, s_now);

        // Assert
        Assert.Same(device, Assert.Single(account.Devices));
        Assert.Same(account, device.Account);
        Assert.NotEqual(Guid.Empty, device.PublicId);
        Assert.Equal("My laptop", device.Name);
        Assert.Equal(DevicePlatform.Linux, device.Platform);
        Assert.Equal(DeviceClient.App, device.Client);
        Assert.Equal(DeviceKind.Full, device.Kind);
        Assert.Equal(Key(1), device.EncryptionPublicKey);
        Assert.Equal(Key(2), device.SigningPublicKey);
        Assert.Equal(s_now, device.SignedInAt);
        Assert.Equal(s_now, device.LastActiveAt);
        Assert.NotNull(device.Session);
        Assert.Same(device, device.Session.Device);
        Assert.Equal(grant.TokenHash, device.Session.RenewalTokenHash);
        Assert.Equal(grant.ExpiresAt, device.Session.RenewalExpiresAt);
        Assert.Null(device.Session.EndedAt);
    }

    [UnitTheory]
    [InlineData("", DevicePlatform.Web, "Web")]
    [InlineData("   ", DevicePlatform.Android, "Android")]
    [InlineData(null, DevicePlatform.Windows, "Windows")]
    public void GivenNoDeviceName_WhenADeviceSignsIn_ThenItIsNamedAfterItsPlatform(string? name,
        DevicePlatform platform, string expected)
    {
        // Arrange
        var account = Account.Open(s_identity, s_now);

        // Act
        var device = account.SignInDevice(Registration(name: name!, platform: platform), Grant(), s_now);

        // Assert
        Assert.Equal(expected, device.Name);
    }

    [UnitFact]
    public void GivenANameOfTheMaximumLength_WhenADeviceSignsIn_ThenItIsKept()
    {
        // Arrange
        var account = Account.Open(s_identity, s_now);
        var name = new string('n', DeviceRegistration.MaximumNameLength);

        // Act
        var device = account.SignInDevice(Registration(name: name), Grant(), s_now);

        // Assert
        Assert.Equal(name, device.Name);
    }

    [UnitFact]
    public void GivenANameOverTheMaximumLength_WhenADeviceSignsIn_ThenItIsRefused()
    {
        // Arrange
        var account = Account.Open(s_identity, s_now);
        var name = new string('n', DeviceRegistration.MaximumNameLength + 1);

        // Act
        var signIn = () => account.SignInDevice(Registration(name: name), Grant(), s_now);

        // Assert
        Assert.Throws<ArgumentException>(signIn);
        Assert.Empty(account.Devices);
    }

    [UnitTheory]
    [InlineData(31, 32)]
    [InlineData(33, 32)]
    [InlineData(32, 0)]
    [InlineData(32, 64)]
    public void GivenAPublicKeyOfTheWrongLength_WhenADeviceSignsIn_ThenItIsRefused(int encryptionLength, int signingLength)
    {
        // Arrange
        var account = Account.Open(s_identity, s_now);
        var registration = Registration(encryption: new byte[encryptionLength], signing: new byte[signingLength]);

        // Act
        var signIn = () => account.SignInDevice(registration, Grant(), s_now);

        // Assert
        Assert.Throws<ArgumentException>(signIn);
    }

    [UnitFact]
    public void GivenAnAgentDeviceOfTheApp_WhenItSignsIn_ThenItIsRefusedBecauseOnlyTheCliCanBeAnAgent()
    {
        // Arrange
        var account = Account.Open(s_identity, s_now);

        // Act
        var signIn = () => account.SignInDevice(Registration(kind: DeviceKind.Agent), Grant(), s_now);

        // Assert
        Assert.Throws<ArgumentException>(signIn);
    }

    [UnitFact]
    public void GivenAnAgentDeviceOfTheCli_WhenItSignsIn_ThenItIsRecordedAsAnAgent()
    {
        // Arrange
        var account = Account.Open(s_identity, s_now);

        // Act
        var device = account.SignInDevice(Registration(client: DeviceClient.Cli, kind: DeviceKind.Agent), Grant(), s_now);

        // Assert
        Assert.Equal(DeviceKind.Agent, device.Kind);
    }

    [UnitFact]
    public void GivenANewAccount_WhenOpened_ThenItHoldsNoNameOrEmailYet()
    {
        // Act
        var account = Account.Open(s_identity, s_now);

        // Assert
        Assert.Null(account.Name);
        Assert.Null(account.Email);
    }

    [UnitFact]
    public void GivenTheIdentitysNameAndEmail_WhenRefreshed_ThenTheAccountKeepsThemTrimmed()
    {
        // Arrange
        var account = Account.Open(s_identity, s_now);

        // Act
        account.RefreshIdentity("  Ada Lovelace ", " ada@example.com ", true);

        // Assert
        Assert.Equal("Ada Lovelace", account.Name);
        Assert.Equal("ada@example.com", account.Email);
    }

    [UnitFact]
    public void GivenAnAccountWithANameAndEmail_WhenRefreshedWithNewOnes_ThenTheNewOnesReplaceThem()
    {
        // Arrange
        var account = Account.Open(s_identity, s_now);
        account.RefreshIdentity("Ada", "ada@example.com", true);

        // Act
        account.RefreshIdentity("Ada Lovelace", "ada.lovelace@example.com", true);

        // Assert
        Assert.Equal("Ada Lovelace", account.Name);
        Assert.Equal("ada.lovelace@example.com", account.Email);
    }

    [UnitTheory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void GivenABlankNameOrEmail_WhenRefreshed_ThenTheAccountHoldsNoneOfIt(string? blank)
    {
        // Arrange
        var account = Account.Open(s_identity, s_now);
        account.RefreshIdentity("Ada", "ada@example.com", true);

        // Act
        account.RefreshIdentity(blank, blank, true);

        // Assert
        Assert.Null(account.Name);
        Assert.Null(account.Email);
    }

    [UnitFact]
    public void GivenTheLongestNameAndEmail_WhenRefreshed_ThenTheyAreKept()
    {
        // Arrange
        var account = Account.Open(s_identity, s_now);
        var name = new string('a', Account.MaximumNameLength);
        var email = new string('e', Account.MaximumEmailLength - "@x.io".Length) + "@x.io";

        // Act
        account.RefreshIdentity(name, email, true);

        // Assert
        Assert.Equal(name, account.Name);
        Assert.Equal(email, account.Email);
    }

    [UnitTheory]
    [InlineData(Account.MaximumNameLength + 1, 10)]
    [InlineData(10, Account.MaximumEmailLength + 1)]
    public void GivenANameOrEmailTooLong_WhenRefreshed_ThenItIsRefusedAndTheAccountIsUnchanged(int nameLength,
        int emailLength)
    {
        // Arrange
        var account = Account.Open(s_identity, s_now);
        account.RefreshIdentity("Ada", "ada@example.com", true);

        // Act
        var refresh = () => account.RefreshIdentity(new string('a', nameLength), new string('e', emailLength), true);

        // Assert
        Assert.Throws<ArgumentException>(refresh);
        Assert.Equal("Ada", account.Name);
        Assert.Equal("ada@example.com", account.Email);
    }

    [UnitTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void GivenAnEmailHeimdallMarksVerifiedOrNot_WhenRefreshed_ThenTheAccountKeepsThatMark(bool verified)
    {
        // Arrange
        var account = Account.Open(s_identity, s_now);
        account.RefreshIdentity("Ada", "ada@example.com", !verified);

        // Act
        account.RefreshIdentity("Ada", "ada@example.com", verified);

        // Assert
        Assert.Equal(verified, account.EmailVerified);
    }

    [UnitTheory]
    [InlineData(null)]
    [InlineData("   ")]
    public void GivenABlankEmailMarkedVerified_WhenRefreshed_ThenTheAccountHasNoVerifiedEmail(string? blank)
    {
        // Arrange
        var account = Account.Open(s_identity, s_now);
        account.RefreshIdentity("Ada", "ada@example.com", true);

        // Act
        account.RefreshIdentity("Ada", blank, true);

        // Assert
        Assert.Null(account.Email);
        Assert.False(account.EmailVerified);
    }

    [UnitFact]
    public void GivenANewAccount_WhenOpened_ThenItHasNoVerifiedEmail() =>
        Assert.False(Account.Open(s_identity, s_now).EmailVerified);
}
