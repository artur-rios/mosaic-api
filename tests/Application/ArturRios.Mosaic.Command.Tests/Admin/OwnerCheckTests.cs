using ArturRios.Mosaic.Command.Admin;
using ArturRios.Mosaic.Command.Handlers;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Util.Test.Attributes;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Admin;

public class OwnerCheckTests
{
    private static readonly Guid s_otherIdentity = Guid.Parse("0b9c8d7e-6f5a-4b3c-9d2e-1f0a9b8c7d6e");

    private readonly SignInTestBed _bed = new();
    private readonly Account _owner;

    public OwnerCheckTests()
    {
        _owner = Account.Open(SignInTestBed.Person, SignInTestBed.Now.AddDays(-30));
        _owner.RefreshIdentity("Ada Lovelace", "Ada@Example.com", true);
        _bed.HeimdallSignsInAsAdmin(SignInTestBed.SignedIn(SignInTestBed.HeimdallToken));
        _bed.TokenReads(HeimdallTokenReading.Trusted(new HeimdallIdentity(SignInTestBed.Person, HeimdallRole.ScopeAdmin)));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private OwnerCheck Check() => new(_bed.Heimdall.Object, _bed.Tokens.Object, _bed.Logger<OwnerCheck>());

    private static OwnerCredentials WithPassword() => new(SignInCommands.Password, null, null, null);

    private static OwnerCredentials WithCode(string? code = SignInCommands.Code, string? recoveryCode = null) =>
        new(null, SignInCommands.ChallengeToken, code, recoveryCode);

    private static void IsRefused(OwnerCheckResult result, GrantRefusal refusal)
    {
        Assert.Equal(OwnerCheckOutcome.Refused, result.Outcome);
        Assert.Equal(refusal, result.Refusal);
    }

    [UnitFact]
    public async Task GivenTheOwnersPassword_WhenChecked_ThenHeimdallSignsInTheAccountsEmailWithoutAScopeAndItIsTheOwner()
    {
        // Act
        var result = await Check().CheckAsync(_owner, WithPassword(), Token);

        // Assert
        Assert.Equal(OwnerCheckOutcome.Owner, result.Outcome);
        _bed.Heimdall.Verify(x => x.SignInAdminAsync("ada@example.com", SignInCommands.Password,
            It.IsAny<CancellationToken>()), Times.Once);
        _bed.Heimdall.Verify(x => x.SignInAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _bed.NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenAnOwnerWithTwoFactorAuthentication_WhenThePasswordIsChecked_ThenTheChallengeComesBackWithTheKnownMethods()
    {
        // Arrange
        _bed.HeimdallSignsInAsAdmin(SignInTestBed.Challenged(SignInCommands.ChallengeToken, "App", "Email", "Sms"));

        // Act
        var result = await Check().CheckAsync(_owner, WithPassword(), Token);

        // Assert
        Assert.Equal(OwnerCheckOutcome.Challenge, result.Outcome);
        Assert.Equal(SignInCommands.ChallengeToken, result.ChallengeToken);
        Assert.Equal(["App", "Email"], result.Methods);
        _bed.Tokens.Verify(x => x.ReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [UnitFact]
    public async Task GivenAChallengeWithoutAToken_WhenThePasswordIsChecked_ThenItIsUnavailable()
    {
        // Arrange
        _bed.HeimdallSignsInAsAdmin(SignInTestBed.Challenged(null, "App"));

        // Act
        var result = await Check().CheckAsync(_owner, WithPassword(), Token);

        // Assert
        IsRefused(result, GrantRefusal.Unavailable);
    }

    [UnitTheory]
    [InlineData(SignInCommands.Code, null)]
    [InlineData(null, SignInCommands.RecoveryCode)]
    public async Task GivenTheChallengesCode_WhenChecked_ThenItIsTheOwner(string? code, string? recoveryCode)
    {
        // Act
        var result = await Check().CheckAsync(_owner, WithCode(code, recoveryCode), Token);

        // Assert
        Assert.Equal(OwnerCheckOutcome.Owner, result.Outcome);
        _bed.Heimdall.Verify(x => x.VerifyTwoFactorAsync(
            new HeimdallTwoFactorRequest(SignInCommands.ChallengeToken, code, recoveryCode),
            It.IsAny<CancellationToken>()), Times.Once);
        _bed.NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenAWrongPassword_WhenChecked_ThenItIsRefusedAsWrongCredentials()
    {
        // Arrange
        _bed.HeimdallSignsInAsAdmin(SignInTestBed.Refused(401, "Invalid credentials."));

        // Act
        var result = await Check().CheckAsync(_owner, WithPassword(), Token);

        // Assert
        IsRefused(result, GrantRefusal.PasswordWrong);
    }

    [UnitTheory]
    [InlineData(VerifyTwoFactorCommandHandler.FactorInvalid, "code-wrong")]
    [InlineData(VerifyTwoFactorCommandHandler.ChallengeTokenInvalid, "challenge-expired")]
    [InlineData(VerifyTwoFactorCommandHandler.ScopeNoLongerEligible, "challenge-expired")]
    public async Task GivenHeimdallRefusesTheCode_WhenChecked_ThenItIsRefusedWithItsCode(string error, string code)
    {
        // Arrange
        _bed.HeimdallVerifies(SignInTestBed.Refused(401, error));

        // Act
        var result = await Check().CheckAsync(_owner, WithCode(), Token);

        // Assert
        Assert.Equal(OwnerCheckOutcome.Refused, result.Outcome);
        Assert.Equal(code, result.Refusal!.Code);
    }

    [UnitFact]
    public async Task GivenHeimdallAsksToWait_WhenChecked_ThenItSaysHowLong()
    {
        // Arrange
        var wait = TimeSpan.FromSeconds(42);
        _bed.HeimdallSignsInAsAdmin(HeimdallResult<HeimdallAnswer<HeimdallSignIn>>.Answer(429,
            new HeimdallAnswer<HeimdallSignIn>(null, ["Too many requests."]), wait));

        // Act
        var result = await Check().CheckAsync(_owner, WithPassword(), Token);

        // Assert
        Assert.Equal(OwnerCheckOutcome.TooManyAttempts, result.Outcome);
        Assert.Equal(wait, result.RetryAfter);
    }

    [UnitTheory]
    [InlineData(HeimdallFailure.Unavailable)]
    [InlineData(HeimdallFailure.UnexpectedResponse)]
    public async Task GivenHeimdallFails_WhenChecked_ThenItIsUnavailable(HeimdallFailure failure)
    {
        // Arrange
        _bed.HeimdallSignsInAsAdmin(SignInTestBed.Failed(failure));
        _bed.HeimdallVerifies(SignInTestBed.Failed(failure));

        // Act
        var password = await Check().CheckAsync(_owner, WithPassword(), Token);
        var code = await Check().CheckAsync(_owner, WithCode(), Token);

        // Assert
        IsRefused(password, GrantRefusal.Unavailable);
        IsRefused(code, GrantRefusal.Unavailable);
    }

    [UnitFact]
    public async Task GivenHeimdallAnswersOutsideItsContract_WhenChecked_ThenItIsUnavailable()
    {
        // Arrange
        _bed.HeimdallSignsInAsAdmin(SignInTestBed.Refused(400, "Bad request."));
        _bed.HeimdallVerifies(SignInTestBed.Refused(403, "Forbidden."));

        // Act
        var password = await Check().CheckAsync(_owner, WithPassword(), Token);
        var code = await Check().CheckAsync(_owner, WithCode(), Token);

        // Assert
        IsRefused(password, GrantRefusal.Unavailable);
        IsRefused(code, GrantRefusal.Unavailable);
    }

    [UnitFact]
    public async Task GivenAForgedOrExpiredToken_WhenChecked_ThenItIsUnavailableAndNotTheOwner()
    {
        // Arrange
        _bed.TokenReads(HeimdallTokenReading.Untrusted);

        // Act
        var result = await Check().CheckAsync(_owner, WithPassword(), Token);

        // Assert
        IsRefused(result, GrantRefusal.Unavailable);
    }

    [UnitFact]
    public async Task GivenAUsersToken_WhenChecked_ThenItIsNotTheOwnerAndTheKindIsLogged()
    {
        // Arrange
        _bed.TokenReads(HeimdallTokenReading.Trusted(new HeimdallIdentity(SignInTestBed.Person, HeimdallRole.User)));

        // Act
        var result = await Check().CheckAsync(_owner, WithPassword(), Token);

        // Assert
        IsRefused(result, GrantRefusal.NotOwner);
        Assert.Contains(_bed.Logs.Entries, entry => entry.ToString().Contains("not a Scope Admin's"));
        _bed.NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenAScopeAdminOfAnotherScopeOrASystemAdmin_WhenChecked_ThenItIsNotTheOwner()
    {
        // Arrange
        _bed.TokenReads(HeimdallTokenReading.OutsideScope);

        // Act
        var result = await Check().CheckAsync(_owner, WithPassword(), Token);

        // Assert
        IsRefused(result, GrantRefusal.NotOwner);
        Assert.Contains(_bed.Logs.Entries,
            entry => entry.ToString().Contains("not a Scope Admin of Mosaic's scope"));
    }

    [UnitFact]
    public async Task GivenAScopeAdminOfMosaicsScopeWhoseIdentityIsNotTheAccounts_WhenChecked_ThenItIsNotTheOwner()
    {
        // Arrange
        _bed.TokenReads(HeimdallTokenReading.Trusted(new HeimdallIdentity(s_otherIdentity, HeimdallRole.ScopeAdmin)));

        // Act
        var result = await Check().CheckAsync(_owner, WithPassword(), Token);

        // Assert
        IsRefused(result, GrantRefusal.NotOwner);
        _bed.NothingSecretWasLogged();
        Assert.DoesNotContain(_bed.Logs.Entries, entry => entry.ToString().Contains(s_otherIdentity.ToString()));
    }

    [UnitFact]
    public async Task GivenARestrictedIdentity_WhenChecked_ThenItIsNotTheOwner()
    {
        // Arrange
        _bed.HeimdallSignsInAsAdmin(SignInTestBed.SignedIn(SignInTestBed.HeimdallToken, restricted: true));

        // Act
        var result = await Check().CheckAsync(_owner, WithPassword(), Token);

        // Assert
        IsRefused(result, GrantRefusal.NotOwner);
        _bed.Tokens.Verify(x => x.ReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [UnitFact]
    public async Task GivenHeimdallAnswersWithoutAToken_WhenChecked_ThenItIsUnavailable()
    {
        // Arrange
        _bed.HeimdallSignsInAsAdmin(SignInTestBed.SignedIn(null));

        // Act
        var result = await Check().CheckAsync(_owner, WithPassword(), Token);

        // Assert
        IsRefused(result, GrantRefusal.Unavailable);
    }

    [UnitFact]
    public async Task GivenAnAccountWithoutAnEmail_WhenThePasswordIsChecked_ThenItIsNotTheOwnerAndHeimdallIsNotAsked()
    {
        // Arrange
        var account = Account.Open(SignInTestBed.Person, SignInTestBed.Now);

        // Act
        var result = await Check().CheckAsync(account, WithPassword(), Token);

        // Assert
        IsRefused(result, GrantRefusal.NotOwner);
        _bed.Heimdall.Verify(x => x.SignInAdminAsync(It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [UnitTheory]
    [InlineData(null, null, null, null, AdminMessages.OwnerReauthenticationRequired)]
    [InlineData("pw", SignInCommands.ChallengeToken, "1", null, AdminMessages.OwnerReauthenticationRequired)]
    [InlineData(null, SignInCommands.ChallengeToken, null, null, AdminMessages.OwnerCodeRequired)]
    [InlineData(null, SignInCommands.ChallengeToken, "1", "R", AdminMessages.OwnerCodeRequired)]
    [InlineData("pw", null, null, null, null)]
    [InlineData(null, SignInCommands.ChallengeToken, "123456", null, null)]
    public void GivenCredentials_WhenTheirProblemIsAsked_ThenOnlyExactlyOneWellFormedWayPasses(string? password,
        string? challenge, string? code, string? recoveryCode, string? expected)
    {
        // Act
        var problem = OwnerCheck.Problem(new OwnerCredentials(password, challenge, code, recoveryCode));

        // Assert
        Assert.Equal(expected, problem);
    }

    [UnitFact]
    public void GivenATooLongCodeOrChallenge_WhenTheirProblemIsAsked_ThenTheyAreWrong()
    {
        // Act
        var code = OwnerCheck.Problem(new OwnerCredentials(null, "c", new string('1', 65), null));
        var challenge = OwnerCheck.Problem(new OwnerCredentials(null, new string('c', 5000), "1", null));

        // Assert
        Assert.Equal(AdminMessages.OwnerCodeWrong, code);
        Assert.Equal(AdminMessages.OwnerChallengeExpired, challenge);
    }
}
