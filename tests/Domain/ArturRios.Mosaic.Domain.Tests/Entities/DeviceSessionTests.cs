using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Domain.Tests.Entities;

public class DeviceSessionTests
{
    private static readonly DateTimeOffset s_signedInAt = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
    private static readonly byte[] s_firstHash = [1, 1, 1];
    private static readonly byte[] s_secondHash = [2, 2, 2];

    private static DeviceSession SignedIn()
    {
        var key = Enumerable.Repeat((byte)7, DeviceRegistration.PublicKeyLength).ToArray();
        var registration = new DeviceRegistration("Laptop", DevicePlatform.Linux, DeviceClient.App, DeviceKind.Full,
            key, key);

        return Account.Open(Guid.NewGuid(), s_signedInAt)
            .SignInDevice(registration, new RenewalGrant(s_firstHash, s_signedInAt.AddDays(30)), s_signedInAt)
            .Session;
    }

    [UnitFact]
    public void GivenASignedInSession_WhenRenewed_ThenItHoldsTheNewTokenRemembersTheUsedOneAndTheDeviceWasActive()
    {
        // Arrange
        var session = SignedIn();
        var now = s_signedInAt.AddHours(2);

        // Act
        session.Renew(new RenewalGrant(s_secondHash, now.AddDays(30)), now);

        // Assert
        Assert.Equal(s_secondHash, session.RenewalTokenHash);
        Assert.Equal(s_firstHash, session.PreviousRenewalTokenHash);
        Assert.Equal(now.AddDays(30), session.RenewalExpiresAt);
        Assert.Equal(now, session.Device.LastActiveAt);
        Assert.False(session.IsEnded);
    }

    [UnitFact]
    public void GivenARenewedSession_WhenItsTokensAreCompared_ThenOnlyTheNewOneIsCurrentAndTheOldOneWasUsed()
    {
        // Arrange
        var session = SignedIn();

        // Act
        session.Renew(new RenewalGrant(s_secondHash, s_signedInAt.AddDays(30)), s_signedInAt);

        // Assert
        Assert.True(session.IsCurrent([2, 2, 2]));
        Assert.False(session.IsCurrent([1, 1, 1]));
        Assert.True(session.WasRenewedFrom([1, 1, 1]));
        Assert.False(session.WasRenewedFrom([2, 2, 2]));
    }

    [UnitFact]
    public void GivenANewSession_WhenAskedWhetherItWasRenewedFromAToken_ThenItWasNot()
    {
        // Arrange
        var session = SignedIn();

        // Act
        var renewed = session.WasRenewedFrom(s_firstHash);

        // Assert
        Assert.False(renewed);
        Assert.Null(session.PreviousRenewalTokenHash);
    }

    [UnitFact]
    public void GivenASession_WhenEnded_ThenItIsEndedFromThatMomentAndEndingItAgainKeepsTheFirstMoment()
    {
        // Arrange
        var session = SignedIn();
        var first = s_signedInAt.AddMinutes(5);

        // Act
        session.End(first);
        session.End(first.AddMinutes(5));

        // Assert
        Assert.True(session.IsEnded);
        Assert.Equal(first, session.EndedAt);
    }

    [UnitFact]
    public void GivenAnEndedSession_WhenRenewed_ThenItIsRefused()
    {
        // Arrange
        var session = SignedIn();
        session.End(s_signedInAt);

        // Act
        var renewing = () => session.Renew(new RenewalGrant(s_secondHash, s_signedInAt.AddDays(30)), s_signedInAt);

        // Assert
        Assert.Throws<InvalidOperationException>(renewing);
        Assert.Equal(s_firstHash, session.RenewalTokenHash);
    }

    [UnitTheory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public void GivenARenewalTokensExpiry_WhenCheckedAtAMoment_ThenItHasExpiredFromThatMomentOn(int secondsAfter,
        bool expired)
    {
        // Arrange
        var session = SignedIn();

        // Act
        var result = session.HasExpiredAt(session.RenewalExpiresAt.AddSeconds(secondsAfter));

        // Assert
        Assert.Equal(expired, result);
    }
}
