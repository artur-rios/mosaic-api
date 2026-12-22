using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Domain.Tests.Entities;

public class KeyReplacementClaimTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    private static Device Device(long id) => new() { Id = id, PublicId = Guid.NewGuid() };

    [UnitFact]
    public void GivenNoClaim_WhenADeviceClaimsIt_ThenItHoldsItForTheLifetime()
    {
        // Arrange
        var claim = new KeyReplacementClaim();
        var device = Device(1);

        // Act
        var given = claim.GiveTo(device, s_now);

        // Assert
        Assert.True(given);
        Assert.Equal(s_now + KeyReplacementClaim.Lifetime, claim.ExpiresAt);
        Assert.True(claim.IsHeldBy(1, s_now.AddSeconds(119)));
        Assert.False(claim.IsHeldBy(1, s_now.AddSeconds(120)));
    }

    [UnitFact]
    public void GivenALiveClaim_WhenAnotherDeviceClaimsIt_ThenItIsRefusedAndTheHolderKeepsIt()
    {
        // Arrange
        var claim = new KeyReplacementClaim();
        claim.GiveTo(Device(1), s_now);

        // Act
        var given = claim.GiveTo(Device(2), s_now.AddMinutes(1));

        // Assert
        Assert.False(given);
        Assert.Equal(1, claim.DeviceId);
        Assert.False(claim.IsHeldBy(2, s_now.AddMinutes(1)));
    }

    [UnitFact]
    public void GivenALiveClaim_WhenItsHolderRenewsIt_ThenItHoldsLonger()
    {
        // Arrange
        var claim = new KeyReplacementClaim();
        var device = Device(1);
        claim.GiveTo(device, s_now);

        // Act
        var given = claim.GiveTo(device, s_now.AddMinutes(1));

        // Assert
        Assert.True(given);
        Assert.Equal(s_now.AddMinutes(1) + KeyReplacementClaim.Lifetime, claim.ExpiresAt);
    }

    [UnitFact]
    public void GivenAClaimItsHolderLeftToExpire_WhenAnotherDeviceClaimsIt_ThenTheOtherHoldsIt()
    {
        // Arrange
        var claim = new KeyReplacementClaim();
        claim.GiveTo(Device(1), s_now);

        // Act
        var given = claim.GiveTo(Device(2), s_now.AddMinutes(3));

        // Assert
        Assert.True(given);
        Assert.True(claim.IsHeldBy(2, s_now.AddMinutes(3)));
    }
}
