using ArturRios.Mosaic.Domain.Pairings;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Domain.Tests.Pairings;

public class PairingCodesTests
{
    [UnitFact]
    public void GivenTheAlphabet_WhenItIsRead_ThenItHas31CharactersWithoutLookAlikes()
    {
        // Act
        var alphabet = PairingCodes.Alphabet;

        // Assert
        Assert.Equal(31, alphabet.Length);
        Assert.Equal(alphabet.Length, alphabet.Distinct().Count());
        Assert.DoesNotContain(alphabet, c => "01ILO".Contains(c, StringComparison.Ordinal));
        Assert.All(alphabet, c => Assert.True(char.IsDigit(c) || char.IsAsciiLetterUpper(c)));
    }

    [UnitFact]
    public void GivenManyNewCodes_WhenTheyAreDrawn_ThenEachHasEightCharactersOfTheAlphabetAndTheyDiffer()
    {
        // Act
        var codes = Enumerable.Range(0, 200).Select(_ => PairingCodes.New()).ToList();

        // Assert
        Assert.All(codes, code =>
        {
            Assert.Equal(PairingCodes.Length, code.Length);
            Assert.All(code, c => Assert.Contains(c, PairingCodes.Alphabet));
        });
        Assert.Equal(codes.Count, codes.Distinct().Count());
    }

    [UnitTheory]
    [InlineData("7KQM4WXD", "7KQM4WXD")]
    [InlineData("7kqm-4wxd", "7KQM4WXD")]
    [InlineData(" 7KQM 4WXD ", "7KQM4WXD")]
    public void GivenATypedCode_WhenNormalized_ThenItIsItsCapitalsWithoutSeparators(string typed, string expected)
    {
        // Act
        var code = PairingCodes.Normalize(typed);

        // Assert
        Assert.Equal(expected, code);
    }

    [UnitTheory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("7KQM4WX")]
    [InlineData("7KQM4WXDA")]
    [InlineData("7KQM4WX0")]
    [InlineData("7KQM4WXI")]
    [InlineData("7KQM4WX!")]
    [InlineData("7KQM-4WXD                                    ")]
    public void GivenTextThatIsNotACode_WhenNormalized_ThenItIsNone(string? typed)
    {
        // Act
        var code = PairingCodes.Normalize(typed);

        // Assert
        Assert.Null(code);
    }

    [UnitFact]
    public void GivenTwoCodes_WhenHashed_ThenEachHashIs32BytesAndOnlyEqualCodesShareOne()
    {
        // Act
        var first = PairingCodes.HashOf("7KQM4WXD");
        var again = PairingCodes.HashOf("7KQM4WXD");
        var other = PairingCodes.HashOf("7KQM4WXE");

        // Assert
        Assert.Equal(32, first.Length);
        Assert.Equal(first, again);
        Assert.NotEqual(first, other);
    }

    [UnitFact]
    public void GivenNewTokens_WhenDrawn_ThenEachIs43Base64UrlCharactersAndTheyDiffer()
    {
        // Act
        var first = PairingTokens.New();
        var second = PairingTokens.New();

        // Assert
        Assert.Equal(43, first.Length);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", first);
        Assert.NotEqual(first, second);
        Assert.Equal(32, PairingTokens.HashOf(first).Length);
    }
}
