using ArturRios.Mosaic.Domain.Sessions;
using ArturRios.Mosaic.Infrastructure.Security;
using ArturRios.Util.Test.Attributes;
using Microsoft.Extensions.Time.Testing;

namespace ArturRios.Mosaic.Infrastructure.Tests.Security;

public class RenewalTokenIssuerTests
{
    [UnitFact]
    public void GivenTheConfiguredLifetime_WhenATokenIsIssued_ThenItExpiresThenAndOnlyItsHashIsKept()
    {
        // Arrange
        var now = new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
        var options = new DeviceSessionOptions { RenewalTokenLifetime = TimeSpan.FromDays(7) };
        var issuer = new RenewalTokenIssuer(options, new FakeTimeProvider(now));

        // Act
        var token = issuer.Issue();

        // Assert
        Assert.Equal(now.AddDays(7), token.ExpiresAt);
        Assert.Equal(RenewalTokens.HashOf(token.Token), token.Hash);
        Assert.NotEqual(token.Token, issuer.Issue().Token);
    }
}
