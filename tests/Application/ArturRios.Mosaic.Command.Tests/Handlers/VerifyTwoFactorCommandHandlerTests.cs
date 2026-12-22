using ArturRios.Mosaic.Command.Handlers;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Util.Test.Attributes;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Handlers;

public class VerifyTwoFactorCommandHandlerTests
{
    private const string FactorInvalid = "The code or recovery code is missing, incorrect, or already used.";
    private const string ChallengeTokenInvalid = "The two-factor challenge is invalid or has expired. Log in again.";
    private const string ScopeNoLongerEligible = "This account is no longer eligible to sign in. Log in again.";

    private readonly SignInTestBed _bed = new();

    private VerifyTwoFactorCommandHandler Handler() =>
        new(_bed.Heimdall.Object, _bed.DeviceSignIn(), _bed.Logger<VerifyTwoFactorCommandHandler>());

    private void HeimdallWasNotAsked() =>
        _bed.Heimdall.Verify(x => x.VerifyTwoFactorAsync(It.IsAny<HeimdallTwoFactorRequest>(),
            It.IsAny<CancellationToken>()), Times.Never);

    [UnitFact]
    public async Task GivenTheRightCode_WhenTheChallengeIsAnswered_ThenTheAccountKeepsThePersonsNameAndEmail()
    {
        // Act
        await Handler().HandleAsync(SignInCommands.Verify());

        // Assert
        var account = Assert.Single(_bed.Accounts.Query());
        Assert.Equal(SignInTestBed.Profile.Name, account.Name);
        Assert.Equal(SignInTestBed.Profile.Email, account.Email);
        _bed.Heimdall.Verify(x => x.ReadOwnProfileAsync(SignInTestBed.HeimdallToken, HeimdallIdentityKind.Person,
            SignInTestBed.Person, It.IsAny<CancellationToken>()));
        _bed.NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenTheRightCode_WhenTheChallengeIsAnswered_ThenTheDeviceIsSignedInAsWithoutAChallenge()
    {
        // Act
        var output = await Handler().HandleAsync(SignInCommands.Verify());

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([IdentityMessages.SignedIn], output.Messages);
        var account = Assert.Single(_bed.Accounts.Query());
        Assert.Equal(SignInTestBed.Person, account.HeimdallIdentityId);
        var device = Assert.Single(account.Devices);
        Assert.Equal(DevicePlatform.Android, device.Platform);
        Assert.Equal(DeviceKind.Full, device.Kind);
        Assert.False(output.Data!.RequiresTwoFactor);
        Assert.Equal(device.PublicId, output.Data.DeviceId);
        Assert.Equal(SignInTestBed.Renewal.Token, output.Data.RenewalToken);
        Assert.False(output.Data.HasVault);
        _bed.Heimdall.Verify(x => x.VerifyTwoFactorAsync(
            new HeimdallTwoFactorRequest(SignInCommands.ChallengeToken, SignInCommands.Code, null),
            It.IsAny<CancellationToken>()));
        _bed.NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenARecoveryCodeWithSpaces_WhenTheChallengeIsAnswered_ThenHeimdallIsGivenItTrimmedAsARecoveryCode()
    {
        // Act
        var output = await Handler().HandleAsync(SignInCommands.Verify(x =>
        {
            x.Code = null;
            x.RecoveryCode = $"  {SignInCommands.RecoveryCode} ";
        }));

        // Assert
        Assert.True(output.Success);
        _bed.Heimdall.Verify(x => x.VerifyTwoFactorAsync(
            new HeimdallTwoFactorRequest(SignInCommands.ChallengeToken, null, SignInCommands.RecoveryCode),
            It.IsAny<CancellationToken>()));
    }

    [UnitTheory]
    [InlineData(null, IdentityMessages.CodeRequired)]
    [InlineData("", IdentityMessages.ChallengeExpired)]
    public async Task GivenAnAnswerMissingItsChallengeOrItsCode_WhenHandled_ThenItIsRefusedAndHeimdallIsNotAsked(
        string? challenge, string expected)
    {
        // Arrange
        var command = SignInCommands.Verify(x =>
        {
            if (challenge is null)
            {
                x.Code = " ";
            }
            else
            {
                x.ChallengeToken = challenge;
            }
        });

        // Act
        var output = await Handler().HandleAsync(command);

        // Assert
        Assert.Equal([expected], output.Errors);
        HeimdallWasNotAsked();
    }

    [UnitFact]
    public async Task GivenAWrongCode_WhenTheChallengeIsAnswered_ThenTheCodeIsWrongAndNothingIsCreated()
    {
        // Arrange
        _bed.HeimdallVerifies(SignInTestBed.Refused(401, FactorInvalid));

        // Act
        var output = await Handler().HandleAsync(SignInCommands.Verify());

        // Assert
        Assert.Equal([IdentityMessages.CodeWrong], output.Errors);
        _bed.NothingWasCreated();
        _bed.NothingSecretWasLogged();
    }

    [UnitTheory]
    [InlineData(ChallengeTokenInvalid)]
    [InlineData(ScopeNoLongerEligible)]
    public async Task GivenAnExpiredOrSpentChallenge_WhenItIsAnswered_ThenTheVisitorIsToldToSignInAgain(string error)
    {
        // Arrange
        _bed.HeimdallVerifies(SignInTestBed.Refused(401, error));

        // Act
        var output = await Handler().HandleAsync(SignInCommands.Verify());

        // Assert
        Assert.Equal([IdentityMessages.ChallengeExpired], output.Errors);
        _bed.NothingWasCreated();
    }

    [UnitFact]
    public async Task GivenHeimdallRefusesForTooManyAttempts_WhenTheChallengeIsAnswered_ThenTheCallerWaitsAsLongAsHeimdallSaid()
    {
        // Arrange
        _bed.HeimdallVerifies(HeimdallResult<HeimdallAnswer<HeimdallSignIn>>.Answer(429, null, TimeSpan.FromSeconds(20)));

        // Act
        var output = await Handler().HandleAsync(SignInCommands.Verify());

        // Assert
        Assert.Equal([IdentityMessages.TooManyAttempts], output.Errors);
        Assert.Equal(TimeSpan.FromSeconds(20), Assert.IsAssignableFrom<IRateLimitedOutput>(output).RetryAfter);
    }

    [UnitFact]
    public async Task GivenATokenOfAnIdentityOutsideMosaicsScope_WhenTheChallengeIsAnswered_ThenTheCredentialsAreWrong()
    {
        // Arrange
        _bed.TokenReads(HeimdallTokenReading.OutsideScope);

        // Act
        var output = await Handler().HandleAsync(SignInCommands.Verify());

        // Assert
        Assert.Equal([IdentityMessages.CredentialsWrong], output.Errors);
        _bed.NothingWasCreated();
    }

    public static TheoryData<string, HeimdallResult<HeimdallAnswer<HeimdallSignIn>>> UnexpectedVerifications() => new()
    {
        { "unreachable", SignInTestBed.Failed(HeimdallFailure.Unavailable) },
        { "outside its contract", SignInTestBed.Failed(HeimdallFailure.UnexpectedResponse) },
        { "a 401 Mosaic does not know", SignInTestBed.Refused(401, "Something else.") },
        { "a 401 without errors", SignInTestBed.Refused(401) },
        { "a 400", SignInTestBed.Refused(400, "Challenge token is required.") },
        { "another challenge", SignInTestBed.Challenged(SignInCommands.ChallengeToken, "App") },
        { "a restricted identity", SignInTestBed.SignedIn(SignInTestBed.HeimdallToken, restricted: true) },
        { "a 200 without a body", HeimdallResult<HeimdallAnswer<HeimdallSignIn>>.Answer(200, null) }
    };

    [UnitTheory]
    [MemberData(nameof(UnexpectedVerifications))]
    public async Task GivenHeimdallUnavailableOrUnexpected_WhenTheChallengeIsAnswered_ThenSignInIsUnavailable(
        string why, HeimdallResult<HeimdallAnswer<HeimdallSignIn>> result)
    {
        // Arrange
        _bed.HeimdallVerifies(result);

        // Act
        var output = await Handler().HandleAsync(SignInCommands.Verify());

        // Assert
        Assert.True(output.Errors.SequenceEqual([IdentityMessages.SignInUnavailable]), why);
        _bed.NothingWasCreated();
        _bed.NothingSecretWasLogged();
    }
}
