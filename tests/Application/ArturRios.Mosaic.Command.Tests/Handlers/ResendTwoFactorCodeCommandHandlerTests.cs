using ArturRios.Mosaic.Command.Handlers;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Util.Test.Attributes;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Handlers;

public class ResendTwoFactorCodeCommandHandlerTests
{
    private readonly SignInTestBed _bed = new();

    private ResendTwoFactorCodeCommandHandler Handler() =>
        new(_bed.Heimdall.Object, _bed.Logger<ResendTwoFactorCodeCommandHandler>());

    private void HeimdallResends(HeimdallResult<HeimdallAnswer<object>> result) =>
        _bed.Heimdall.Setup(x => x.ResendTwoFactorCodeAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);

    private static ResendTwoFactorCodeCommand Command(string? challenge = SignInCommands.ChallengeToken) =>
        new() { ChallengeToken = challenge };

    [UnitFact]
    public async Task GivenAChallenge_WhenItsCodeIsResent_ThenHeimdallIsAskedAndTheAnswerSaysNothingAboutTheChallenge()
    {
        // Arrange
        HeimdallResends(HeimdallResult<HeimdallAnswer<object>>.Answer(200, new HeimdallAnswer<object>(null)));

        // Act
        var output = await Handler().HandleAsync(Command($" {SignInCommands.ChallengeToken} "));

        // Assert
        Assert.True(output.Success);
        Assert.Equal([IdentityMessages.CodeResent], output.Messages);
        _bed.Heimdall.Verify(x => x.ResendTwoFactorCodeAsync(SignInCommands.ChallengeToken, It.IsAny<CancellationToken>()));
        _bed.NothingSecretWasLogged();
    }

    [UnitTheory]
    [InlineData(null)]
    [InlineData("  ")]
    public async Task GivenNoChallenge_WhenACodeIsAskedFor_ThenTheVisitorIsToldToSignInAgainAndHeimdallIsNotAsked(
        string? challenge)
    {
        // Act
        var output = await Handler().HandleAsync(Command(challenge));

        // Assert
        Assert.Equal([IdentityMessages.ChallengeExpired], output.Errors);
        _bed.Heimdall.Verify(x => x.ResendTwoFactorCodeAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [UnitFact]
    public async Task GivenHeimdallRefusesForTooManyAttempts_WhenACodeIsAskedFor_ThenTheCallerWaitsAsLongAsHeimdallSaid()
    {
        // Arrange
        HeimdallResends(HeimdallResult<HeimdallAnswer<object>>.Answer(429, null, TimeSpan.FromSeconds(15)));

        // Act
        var output = await Handler().HandleAsync(Command());

        // Assert
        Assert.Equal([IdentityMessages.TooManyAttempts], output.Errors);
        Assert.Equal(TimeSpan.FromSeconds(15), Assert.IsAssignableFrom<IRateLimitedOutput>(output).RetryAfter);
    }

    public static TheoryData<string, HeimdallResult<HeimdallAnswer<object>>> UnexpectedResends() => new()
    {
        { "unreachable", HeimdallResult<HeimdallAnswer<object>>.Failed(HeimdallFailure.Unavailable) },
        { "outside its contract", HeimdallResult<HeimdallAnswer<object>>.Failed(HeimdallFailure.UnexpectedResponse) },
        { "a 400", HeimdallResult<HeimdallAnswer<object>>.Answer(400, new HeimdallAnswer<object>(null, ["Bad."])) },
        { "a 401", HeimdallResult<HeimdallAnswer<object>>.Answer(401, null) }
    };

    [UnitTheory]
    [MemberData(nameof(UnexpectedResends))]
    public async Task GivenHeimdallUnavailableOrUnexpected_WhenACodeIsAskedFor_ThenSignInIsUnavailable(string why,
        HeimdallResult<HeimdallAnswer<object>> result)
    {
        // Arrange
        HeimdallResends(result);

        // Act
        var output = await Handler().HandleAsync(Command());

        // Assert
        Assert.True(output.Errors.SequenceEqual([IdentityMessages.SignInUnavailable]), why);
        _bed.NothingSecretWasLogged();
    }
}
