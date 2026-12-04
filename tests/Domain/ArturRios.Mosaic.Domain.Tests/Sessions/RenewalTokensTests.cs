using System.Security.Cryptography;
using System.Text;
using ArturRios.Mosaic.Domain.Sessions;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Domain.Tests.Sessions;

public class RenewalTokensTests
{
    [UnitFact]
    public void GivenNothing_WhenATokenIsMade_ThenItIs32RandomBytesInBase64Url()
    {
        // Act
        var token = RenewalTokens.New();

        // Assert
        Assert.Equal(43, token.Length);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", token);
        Assert.Equal(32, System.Buffers.Text.Base64Url.DecodeFromChars(token).Length);
    }

    [UnitFact]
    public void GivenTwoTokens_WhenMade_ThenTheyDiffer()
    {
        // Act
        var first = RenewalTokens.New();
        var second = RenewalTokens.New();

        // Assert
        Assert.NotEqual(first, second);
    }

    [UnitFact]
    public void GivenAToken_WhenHashed_ThenItIsTheSha256OfItsText()
    {
        // Arrange
        var token = RenewalTokens.New();

        // Act
        var hash = RenewalTokens.HashOf(token);

        // Assert
        Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(token)), hash);
        Assert.Equal(hash, RenewalTokens.HashOf(token));
    }
}
