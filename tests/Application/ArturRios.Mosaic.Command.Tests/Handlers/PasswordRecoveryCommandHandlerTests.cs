using ArturRios.Mosaic.Command.Handlers;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Util.Test.Attributes;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Handlers;

public class PasswordRecoveryCommandHandlerTests
{
    private readonly SignInTestBed _bed = new();

    private PasswordRecoveryCommandHandler Handler() =>
        new(_bed.Heimdall.Object, _bed.Limiter.Object, _bed.Logger<PasswordRecoveryCommandHandler>());

    private void HeimdallAnswers(HeimdallResult<HeimdallAnswer<object>> result) =>
        _bed.Heimdall.Setup(x => x.RequestPasswordResetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);

    private static HeimdallResult<HeimdallAnswer<object>> Requested() =>
        HeimdallResult<HeimdallAnswer<object>>.Answer(200,
            new HeimdallAnswer<object>(null, Messages: ["If the email exists, a reset link has been sent."]));

    private static PasswordRecoveryCommand Command(string? email = SignInCommands.Email) => new() { Email = email };

    private void HeimdallWasNotAsked() =>
        _bed.Heimdall.Verify(x => x.RequestPasswordResetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);

    [UnitFact]
    public async Task GivenAnEmail_WhenAResetIsAskedFor_ThenHeimdallIsAskedAndTheAnswerSaysOnlyThatALinkMayBeOnItsWay()
    {
        // Arrange
        HeimdallAnswers(Requested());

        // Act
        var output = await Handler().HandleAsync(Command($" {SignInCommands.Email} "));

        // Assert
        Assert.True(output.Success);
        Assert.Equal([IdentityMessages.PasswordResetRequested], output.Messages);
        Assert.Empty(output.Errors);
        _bed.Heimdall.Verify(x => x.RequestPasswordResetAsync(SignInCommands.Email, It.IsAny<CancellationToken>()));
        _bed.Heimdall.Verify(x => x.RequestOwnerPasswordResetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _bed.Limiter.Verify(x => x.TryAcquire(PasswordRecoveryCommandHandler.RateLimitScope, SignInCommands.Email));
        _bed.NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenAnAddressHeimdallKnowsAndOneItDoesNot_WhenEachAsksForAReset_ThenBothAreAnsweredAlike()
    {
        // Arrange: Heimdall answers alike by contract, whoever the address belongs to (FR-AC-06).
        HeimdallAnswers(Requested());

        // Act
        var registered = await Handler().HandleAsync(Command("ada@example.com"));
        var unknown = await Handler().HandleAsync(Command("nobody@example.com"));

        // Assert
        Assert.Equal(registered.Success, unknown.Success);
        Assert.Equal(registered.Messages, unknown.Messages);
        Assert.Equal(registered.Errors, unknown.Errors);
        Assert.IsType<PasswordRecoveryCommandOutput>(registered.Data);
        Assert.IsType<PasswordRecoveryCommandOutput>(unknown.Data);
    }

    [UnitTheory]
    [InlineData(null, IdentityMessages.EmailRequired)]
    [InlineData("  ", IdentityMessages.EmailRequired)]
    [InlineData("ada", IdentityMessages.EmailInvalid)]
    public async Task GivenAMissingOrMalformedEmail_WhenAResetIsAskedFor_ThenItIsNamedAndHeimdallIsNotAsked(
        string? email, string expected)
    {
        // Act
        var output = await Handler().HandleAsync(Command(email));

        // Assert
        Assert.Equal([expected], output.Errors);
        HeimdallWasNotAsked();
    }

    [UnitFact]
    public async Task GivenTheEmailsBudgetSpent_WhenAResetIsAskedFor_ThenTheCallerWaitsTheWindowAndHeimdallIsNotAsked()
    {
        // Arrange
        _bed.Limiter.Setup(x => x.TryAcquire(PasswordRecoveryCommandHandler.RateLimitScope, SignInCommands.Email))
            .Returns(false);

        // Act
        var output = await Handler().HandleAsync(Command(SignInCommands.Email.ToUpperInvariant()));

        // Assert
        Assert.Equal([IdentityMessages.TooManyAttempts], output.Errors);
        Assert.Equal(TimeSpan.FromMinutes(5), Assert.IsAssignableFrom<IRateLimitedOutput>(output).RetryAfter);
        HeimdallWasNotAsked();
    }

    [UnitFact]
    public async Task GivenHeimdallRefusesForTooManyAttempts_WhenAResetIsAskedFor_ThenTheCallerWaitsAsLongAsHeimdallSaid()
    {
        // Arrange
        HeimdallAnswers(HeimdallResult<HeimdallAnswer<object>>.Answer(429, null, TimeSpan.FromSeconds(42)));

        // Act
        var output = await Handler().HandleAsync(Command());

        // Assert
        Assert.Equal([IdentityMessages.TooManyAttempts], output.Errors);
        Assert.Equal(TimeSpan.FromSeconds(42), Assert.IsAssignableFrom<IRateLimitedOutput>(output).RetryAfter);
    }

    public static TheoryData<string, HeimdallResult<HeimdallAnswer<object>>> UnexpectedAnswers() => new()
    {
        { "unreachable", HeimdallResult<HeimdallAnswer<object>>.Failed(HeimdallFailure.Unavailable) },
        { "outside its contract", HeimdallResult<HeimdallAnswer<object>>.Failed(HeimdallFailure.UnexpectedResponse) },
        { "a 400", HeimdallResult<HeimdallAnswer<object>>.Answer(400, new HeimdallAnswer<object>(null, ["Email is not valid."])) },
        { "a 401", HeimdallResult<HeimdallAnswer<object>>.Answer(401, null) },
        { "a 202", HeimdallResult<HeimdallAnswer<object>>.Answer(202, null) }
    };

    [UnitTheory]
    [MemberData(nameof(UnexpectedAnswers))]
    public async Task GivenHeimdallUnavailableOrUnexpected_WhenAResetIsAskedFor_ThenPasswordResetIsUnavailable(
        string why, HeimdallResult<HeimdallAnswer<object>> result)
    {
        // Arrange
        HeimdallAnswers(result);

        // Act
        var output = await Handler().HandleAsync(Command());

        // Assert
        Assert.True(output.Errors.SequenceEqual([IdentityMessages.PasswordResetUnavailable]), why);
        Assert.IsNotType<RateLimitedOutput<PasswordRecoveryCommandOutput?>>(output);
        Assert.Single(_bed.Logs.Entries);
        _bed.NothingSecretWasLogged();
    }
}
