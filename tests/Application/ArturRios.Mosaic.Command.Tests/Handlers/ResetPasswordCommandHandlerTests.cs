using ArturRios.Mosaic.Command.Handlers;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Command.Validators;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Util.Test.Attributes;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Handlers;

public class ResetPasswordCommandHandlerTests
{
    public const string ResetToken = "Zk3qT9vLm2Xp8RwB4nC7yH1sD6fJ0gK5aE2uV9iO3tQ8rW1z";
    public const string NewPassword = "a brand new password";

    private readonly SignInTestBed _bed = new();

    private ResetPasswordCommandHandler Handler() =>
        new(_bed.Heimdall.Object, _bed.Logger<ResetPasswordCommandHandler>());

    private void HeimdallAnswers(HeimdallResult<HeimdallAnswer<object>> result) =>
        _bed.Heimdall.Setup(x => x.ResetPasswordAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);

    private static HeimdallResult<HeimdallAnswer<object>> Refused(int status, params string[] errors) =>
        HeimdallResult<HeimdallAnswer<object>>.Answer(status, new HeimdallAnswer<object>(null, errors));

    private static ResetPasswordCommand Command(string? token = ResetToken, string? password = NewPassword) =>
        new() { Token = token, NewPassword = password };

    private void HeimdallWasNotAsked() =>
        _bed.Heimdall.Verify(x => x.ResetPasswordAsync(It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.Never);

    private void NothingSecretWasLogged()
    {
        _bed.NothingSecretWasLogged();

        foreach (var entry in _bed.Logs.Entries)
        {
            Assert.DoesNotContain(ResetToken, entry.ToString());
            Assert.DoesNotContain(NewPassword, entry.ToString());
        }
    }

    [UnitFact]
    public async Task GivenTheEmailedTokenAndANewPassword_WhenTheyAreSent_ThenHeimdallSetsItAndTheVaultPassphraseIsSaidToBeUnchanged()
    {
        // Arrange
        HeimdallAnswers(HeimdallResult<HeimdallAnswer<object>>.Answer(200,
            new HeimdallAnswer<object>(null, Messages: ["Password reset successfully."])));

        // Act
        var output = await Handler().HandleAsync(Command($" {ResetToken} "));

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([IdentityMessages.PasswordChanged], output.Messages);
        Assert.Contains("passphrase", IdentityMessages.PasswordChanged);
        Assert.IsType<ResetPasswordCommandOutput>(output.Data);
        _bed.Heimdall.Verify(x => x.ResetPasswordAsync(ResetToken, NewPassword, It.IsAny<CancellationToken>()));
        NothingSecretWasLogged();
    }

    [UnitTheory]
    [InlineData("Invalid token.")]
    [InlineData("Token expired.")]
    [InlineData("Token already used.")]
    [InlineData("Token is required.")]
    public async Task GivenATokenHeimdallRefuses_WhenTheNewPasswordIsSent_ThenTheLinkNoLongerWorks(string heimdallSays)
    {
        // Arrange
        HeimdallAnswers(Refused(400, heimdallSays));

        // Act
        var output = await Handler().HandleAsync(Command());

        // Assert
        Assert.Equal([IdentityMessages.ResetLinkUnusable], output.Errors);
        Assert.DoesNotContain(heimdallSays, output.Errors);
    }

    [UnitTheory]
    [InlineData(null)]
    [InlineData("   ")]
    public async Task GivenNoToken_WhenTheNewPasswordIsSent_ThenTheLinkNoLongerWorksAndHeimdallIsNotAsked(string? token)
    {
        // Act
        var output = await Handler().HandleAsync(Command(token, password: null));

        // Assert
        Assert.Equal([IdentityMessages.ResetLinkUnusable], output.Errors);
        HeimdallWasNotAsked();
    }

    [UnitFact]
    public async Task GivenATokenLongerThanAnyHeimdallIssues_WhenSent_ThenTheLinkNoLongerWorksAndHeimdallIsNotAsked()
    {
        // Act
        var output = await Handler().HandleAsync(
            Command(new string('a', ResetPasswordCommandValidator.MaximumTokenLength + 1)));

        // Assert
        Assert.Equal([IdentityMessages.ResetLinkUnusable], output.Errors);
        HeimdallWasNotAsked();
    }

    [UnitTheory]
    [InlineData(null, IdentityMessages.PasswordRequired)]
    [InlineData("", IdentityMessages.PasswordRequired)]
    [InlineData("1234567", IdentityMessages.PasswordTooShort)]
    public async Task GivenANewPasswordBelowHeimdallsRules_WhenSent_ThenTheFieldSaysWhyAndHeimdallIsNotAsked(
        string? password, string expected)
    {
        // Act
        var output = await Handler().HandleAsync(Command(password: password));

        // Assert
        Assert.Equal([expected], output.Errors);
        HeimdallWasNotAsked();
    }

    [UnitTheory]
    [InlineData("Password is required.", IdentityMessages.PasswordRequired)]
    [InlineData("Password must be at least 8 characters.", IdentityMessages.PasswordTooShort)]
    public async Task GivenHeimdallRefusingTheNewPassword_WhenSent_ThenTheFieldSaysWhyInMosaicsWords(string heimdallSays,
        string expected)
    {
        // Arrange
        HeimdallAnswers(Refused(400, heimdallSays));

        // Act
        var output = await Handler().HandleAsync(Command());

        // Assert
        Assert.Equal([expected], output.Errors);
    }

    [UnitFact]
    public async Task GivenHeimdallRefusesForTooManyAttempts_WhenSent_ThenTheCallerWaitsAsLongAsHeimdallSaid()
    {
        // Arrange
        HeimdallAnswers(HeimdallResult<HeimdallAnswer<object>>.Answer(429, null, TimeSpan.FromSeconds(12)));

        // Act
        var output = await Handler().HandleAsync(Command());

        // Assert
        Assert.Equal([IdentityMessages.TooManyAttempts], output.Errors);
        Assert.Equal(TimeSpan.FromSeconds(12), Assert.IsAssignableFrom<IRateLimitedOutput>(output).RetryAfter);
    }

    public static TheoryData<string, HeimdallResult<HeimdallAnswer<object>>> UnexpectedAnswers() => new()
    {
        { "unreachable", HeimdallResult<HeimdallAnswer<object>>.Failed(HeimdallFailure.Unavailable) },
        { "outside its contract", HeimdallResult<HeimdallAnswer<object>>.Failed(HeimdallFailure.UnexpectedResponse) },
        { "a 400 it does not document", Refused(400, "Something else.") },
        { "a 400 without errors", Refused(400) },
        { "a 400 without a body", HeimdallResult<HeimdallAnswer<object>>.Answer(400, null) },
        { "a 401", Refused(401, "Unauthorized.") },
        { "a 204", HeimdallResult<HeimdallAnswer<object>>.Answer(204, null) }
    };

    [UnitTheory]
    [MemberData(nameof(UnexpectedAnswers))]
    public async Task GivenHeimdallUnavailableOrUnexpected_WhenSent_ThenPasswordResetIsUnavailable(string why,
        HeimdallResult<HeimdallAnswer<object>> result)
    {
        // Arrange
        HeimdallAnswers(result);

        // Act
        var output = await Handler().HandleAsync(Command());

        // Assert
        Assert.True(output.Errors.SequenceEqual([IdentityMessages.PasswordResetUnavailable]), why);
        Assert.Single(_bed.Logs.Entries);
        NothingSecretWasLogged();
    }
}
