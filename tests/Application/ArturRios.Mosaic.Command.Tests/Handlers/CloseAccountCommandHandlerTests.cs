using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mosaic.Command.Handlers;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Mosaic.Shared.Storage;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Output;
using ArturRios.Util.Test.Attributes;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Handlers;

public class CloseAccountCommandHandlerTests
{
    private const string ChallengeToken = SignInCommands.ChallengeToken;

    private static readonly Guid s_otherPerson = Guid.Parse("0b9c8d7e-6f5a-4b3c-9d2e-1f0a9b8c7d6e");

    private readonly SignInTestBed _bed = new();
    private readonly List<string> _steps = [];
    private readonly RecordingAccounts _accounts;
    private readonly Mock<ISubscriptionCanceller> _subscriptions = new(MockBehavior.Strict);
    private readonly Mock<IAccountContentEraser> _contents = new(MockBehavior.Strict);
    private readonly Mock<ILiveConnections> _connections = new(MockBehavior.Strict);
    private readonly Account _account;
    private readonly Account _otherAccount;

    public CloseAccountCommandHandlerTests()
    {
        _accounts = new RecordingAccounts(_bed.Accounts, _steps);
        _subscriptions.Setup(x => x.CancelAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback(() => _steps.Add("cancel")).ReturnsAsync(true);
        _contents.Setup(x => x.EraseAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback(() => _steps.Add("erase")).Returns(Task.CompletedTask);
        _connections.Setup(x => x.CloseAccountAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback(() => _steps.Add("close-connections")).Returns(Task.CompletedTask);

        _account = OpenAccount(SignInTestBed.Person, SignInCommands.Email);
        _otherAccount = OpenAccount(s_otherPerson, "grace@example.com");
    }

    private Account OpenAccount(Guid identityId, string? email)
    {
        var key = Enumerable.Repeat((byte)5, DeviceRegistration.PublicKeyLength).ToArray();
        var account = Account.Open(identityId, SignInTestBed.Now.AddDays(-30));
        account.RefreshIdentity(SignInTestBed.Profile.Name, email, true);
        account.SignInDevice(new DeviceRegistration("Laptop", DevicePlatform.Linux, DeviceClient.App, DeviceKind.Full,
            key, key), new RenewalGrant([1, 2, 3], SignInTestBed.Now.AddDays(30)), SignInTestBed.Now);
        _bed.Accounts.CreateAsync(account, TestContext.Current.CancellationToken).GetAwaiter().GetResult();

        return account;
    }

    private CloseAccountCommandHandler Handler() =>
        new(_accounts, _bed.Heimdall.Object, _bed.Tokens.Object, _subscriptions.Object, _contents.Object,
            _connections.Object, _bed.Limiter.Object, _bed.Logger<CloseAccountCommandHandler>());

    private CloseAccountCommand WithPassword(Action<CloseAccountCommand>? change = null)
    {
        var command = new CloseAccountCommand { AccountId = _account.PublicId, Password = SignInCommands.Password };
        change?.Invoke(command);

        return command;
    }

    private CloseAccountCommand WithCode(string? code = SignInCommands.Code, string? recoveryCode = null) => new()
    {
        AccountId = _account.PublicId,
        ChallengeToken = ChallengeToken,
        Code = code,
        RecoveryCode = recoveryCode
    };

    private CloseAccountCommand WithGoogle(string? idToken = null) => new()
    {
        AccountId = _account.PublicId,
        IdToken = idToken ?? SignInCommands.GoogleIdToken(),
        Nonce = SignInCommands.Nonce
    };

    private static void IsClosed(DataOutput<CloseAccountCommandOutput?> output)
    {
        Assert.True(output.Success);
        Assert.Equal([AccountMessages.AccountClosed], output.Messages);
        Assert.True(output.Data!.Closed);
        Assert.False(output.Data.RequiresTwoFactor);
    }

    private void IsRefused(DataOutput<CloseAccountCommandOutput?> output, string error)
    {
        Assert.False(output.Success);
        Assert.Equal([error], output.Errors);
        NothingWasDeleted();
    }

    private void NothingWasDeleted()
    {
        Assert.Empty(_steps);
        Assert.Equal(2, _bed.Accounts.Query().Count());
        _subscriptions.Verify(x => x.CancelAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private void OnlyTheAccountIsGone()
    {
        Assert.Equal([_otherAccount], _bed.Accounts.Query());
        _subscriptions.Verify(x => x.CancelAsync(_account.PublicId, It.IsAny<CancellationToken>()), Times.Once);
        _contents.Verify(x => x.EraseAsync(_account.PublicId, It.IsAny<CancellationToken>()), Times.Once);
        _connections.Verify(x => x.CloseAccountAsync(_account.PublicId, It.IsAny<CancellationToken>()), Times.Once);
    }

    private void HeimdallWasNotAsked()
    {
        _bed.Heimdall.Verify(x => x.SignInAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _bed.Heimdall.Verify(x => x.VerifyTwoFactorAsync(It.IsAny<HeimdallTwoFactorRequest>(),
            It.IsAny<CancellationToken>()), Times.Never);
        _bed.Heimdall.Verify(x => x.GoogleSignInAsync(It.IsAny<HeimdallGoogleSignInRequest>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    private void TokenNamesAnotherIdentity() =>
        _bed.TokenReads(HeimdallTokenReading.Trusted(new HeimdallIdentity(s_otherPerson, HeimdallRole.User)));

    [UnitFact]
    public async Task GivenTheAccountsOwnPassword_WhenTheAccountIsClosed_ThenItsSubscriptionIsCancelledBeforeItsRecordsAreDeleted()
    {
        // Act
        var output = await Handler().HandleAsync(WithPassword());

        // Assert
        IsClosed(output);
        Assert.Equal(["cancel", "delete", "erase", "close-connections"], _steps);
        OnlyTheAccountIsGone();
        _bed.Heimdall.Verify(x => x.SignInAsync(SignInCommands.Email, SignInCommands.Password,
            It.IsAny<CancellationToken>()), Times.Once);
        _bed.NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenAnIdentityWithTwoFactorAuthentication_WhenItsPasswordIsGiven_ThenTheChallengeIsAnsweredAndNothingIsDeleted()
    {
        // Arrange
        _bed.HeimdallSignsIn(SignInTestBed.Challenged(ChallengeToken, "App", "Email", "Sms"));

        // Act
        var output = await Handler().HandleAsync(WithPassword());

        // Assert
        Assert.True(output.Success);
        Assert.Equal([AccountMessages.CloseTwoFactorRequired], output.Messages);
        Assert.True(output.Data!.RequiresTwoFactor);
        Assert.False(output.Data.Closed);
        Assert.Equal(ChallengeToken, output.Data.ChallengeToken);
        Assert.Equal(["App", "Email"], output.Data.TwoFactorMethods);
        NothingWasDeleted();
    }

    [UnitFact]
    public async Task GivenAChallengeWithoutAToken_WhenThePasswordIsGiven_ThenTheClosureIsUnavailable()
    {
        // Arrange
        _bed.HeimdallSignsIn(SignInTestBed.Challenged(null, "App"));

        // Act
        var output = await Handler().HandleAsync(WithPassword());

        // Assert
        IsRefused(output, AccountMessages.CloseUnavailable);
    }

    [UnitTheory]
    [InlineData(SignInCommands.Code, null)]
    [InlineData(null, SignInCommands.RecoveryCode)]
    public async Task GivenTheChallengesCodeOrARecoveryCode_WhenTheAccountIsClosed_ThenItIsClosed(string? code,
        string? recoveryCode)
    {
        // Act
        var output = await Handler().HandleAsync(WithCode(code, recoveryCode));

        // Assert
        IsClosed(output);
        OnlyTheAccountIsGone();
        _bed.Heimdall.Verify(x => x.VerifyTwoFactorAsync(new HeimdallTwoFactorRequest(ChallengeToken, code, recoveryCode),
            It.IsAny<CancellationToken>()), Times.Once);
        _bed.NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenTheAccountsGoogleAccount_WhenTheAccountIsClosed_ThenItIsClosedWithoutAnInvitationCode()
    {
        // Act
        var output = await Handler().HandleAsync(WithGoogle());

        // Assert
        IsClosed(output);
        OnlyTheAccountIsGone();
        _bed.Heimdall.Verify(x => x.GoogleSignInAsync(
            new HeimdallGoogleSignInRequest(SignInCommands.GoogleIdToken(), SignInCommands.Nonce, null),
            It.IsAny<CancellationToken>()), Times.Once);
        _bed.NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenAnAgentDevice_WhenItClosesTheAccount_ThenItIsRefusedBeforeHeimdallIsAsked()
    {
        // Act
        var output = await Handler().HandleAsync(WithPassword(x => x.DeviceKind = DeviceKind.Agent));

        // Assert
        IsRefused(output, AccountMessages.AgentDeviceCannotClose);
        HeimdallWasNotAsked();
    }

    [UnitFact]
    public async Task GivenNoReauthentication_WhenTheAccountIsClosed_ThenItIsAskedForAndHeimdallIsNotAsked()
    {
        // Act
        var output = await Handler().HandleAsync(new CloseAccountCommand { AccountId = _account.PublicId });

        // Assert
        IsRefused(output, AccountMessages.ReauthenticationRequired);
        HeimdallWasNotAsked();
    }

    [UnitFact]
    public async Task GivenAnAccountThatNoLongerExists_WhenItIsClosed_ThenItIsNotFound()
    {
        // Act
        var output = await Handler().HandleAsync(WithPassword(x => x.AccountId = Guid.NewGuid()));

        // Assert
        IsRefused(output, AccountMessages.AccountNotFound);
        HeimdallWasNotAsked();
    }

    [UnitFact]
    public async Task GivenTooManyClosuresOfTheAccount_WhenAnotherComes_ThenItIsRefusedWithTheWindowAndHeimdallIsNotAsked()
    {
        // Arrange
        _bed.Limiter.Setup(x => x.TryAcquire(CloseAccountCommandHandler.RateLimitScope, _account.PublicId.ToString()))
            .Returns(false);

        // Act
        var output = await Handler().HandleAsync(WithPassword());

        // Assert
        IsRefused(output, IdentityMessages.TooManyAttempts);
        Assert.Equal(TimeSpan.FromMinutes(5), Assert.IsAssignableFrom<IRateLimitedOutput>(output).RetryAfter);
        HeimdallWasNotAsked();
    }

    [UnitFact]
    public async Task GivenAnAccountWithoutAnEmailYet_WhenItsPasswordIsGiven_ThenTheUserIsAskedToSignInAgainFirst()
    {
        // Arrange
        _account.RefreshIdentity(null, null, false);

        // Act
        var output = await Handler().HandleAsync(WithPassword());

        // Assert
        IsRefused(output, AccountMessages.CloseEmailUnknown);
        HeimdallWasNotAsked();
    }

    [UnitFact]
    public async Task GivenAWrongPassword_WhenTheAccountIsClosed_ThenItIsRefusedAsAForbiddenReauthenticationAndNothingIsDeleted()
    {
        // Arrange
        _bed.HeimdallSignsIn(SignInTestBed.Refused(401, "Invalid credentials."));

        // Act
        var output = await Handler().HandleAsync(WithPassword());

        // Assert
        IsRefused(output, AccountMessages.ClosePasswordWrong);
        Assert.Equal(403, AccountMessageMap.Statuses[AccountMessages.ClosePasswordWrong]);
        _bed.NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenAWrongCode_WhenTheAccountIsClosed_ThenItIsRefusedAndNothingIsDeleted()
    {
        // Arrange
        _bed.HeimdallVerifies(SignInTestBed.Refused(401, VerifyTwoFactorCommandHandler.FactorInvalid));

        // Act
        var output = await Handler().HandleAsync(WithCode());

        // Assert
        IsRefused(output, AccountMessages.CloseCodeWrong);
    }

    [UnitTheory]
    [InlineData(VerifyTwoFactorCommandHandler.ChallengeTokenInvalid)]
    [InlineData(VerifyTwoFactorCommandHandler.ScopeNoLongerEligible)]
    public async Task GivenAChallengeHeimdallNoLongerAccepts_WhenItIsAnswered_ThenTheConfirmationHasExpired(string error)
    {
        // Arrange
        _bed.HeimdallVerifies(SignInTestBed.Refused(401, error));

        // Act
        var output = await Handler().HandleAsync(WithCode());

        // Assert
        IsRefused(output, AccountMessages.CloseChallengeExpired);
    }

    [UnitFact]
    public async Task GivenAChallengeAnsweredWithAnotherChallenge_WhenItIsAnswered_ThenTheClosureIsUnavailable()
    {
        // Arrange
        _bed.HeimdallVerifies(SignInTestBed.Challenged(ChallengeToken, "App"));

        // Act
        var output = await Handler().HandleAsync(WithCode());

        // Assert
        IsRefused(output, AccountMessages.CloseUnavailable);
    }

    [UnitFact]
    public async Task GivenAChallengeOfAnotherIdentity_WhenItIsAnswered_ThenTheReauthenticationIsRefusedAndNothingIsDeleted()
    {
        // Arrange
        TokenNamesAnotherIdentity();

        // Act
        var output = await Handler().HandleAsync(WithCode());

        // Assert
        IsRefused(output, AccountMessages.CloseWrongIdentity);
        _bed.NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenAGoogleAccountOfAnotherIdentity_WhenTheAccountIsClosed_ThenTheReauthenticationIsRefusedAndNothingIsDeleted()
    {
        // Arrange
        TokenNamesAnotherIdentity();

        // Act
        var output = await Handler().HandleAsync(WithGoogle());

        // Assert
        IsRefused(output, AccountMessages.CloseWrongIdentity);
    }

    [UnitFact]
    public async Task GivenATokenOfSomeoneOutsideTheScope_WhenTheAccountIsClosed_ThenTheReauthenticationIsRefused()
    {
        // Arrange
        _bed.TokenReads(HeimdallTokenReading.OutsideScope);

        // Act
        var output = await Handler().HandleAsync(WithPassword());

        // Assert
        IsRefused(output, AccountMessages.CloseWrongIdentity);
    }

    [UnitFact]
    public async Task GivenAScopeAdminsTokenOfTheAccountsIdentity_WhenTheAccountIsClosed_ThenItIsClosed()
    {
        // Arrange
        _bed.TokenReads(HeimdallTokenReading.Trusted(new HeimdallIdentity(SignInTestBed.Person, HeimdallRole.ScopeAdmin)));

        // Act
        var output = await Handler().HandleAsync(WithPassword());

        // Assert
        IsClosed(output);
    }

    [UnitFact]
    public async Task GivenATokenThatCannotBeTrusted_WhenTheAccountIsClosed_ThenTheClosureIsUnavailable()
    {
        // Arrange
        _bed.TokenReads(HeimdallTokenReading.Untrusted);

        // Act
        var output = await Handler().HandleAsync(WithPassword());

        // Assert
        IsRefused(output, AccountMessages.CloseUnavailable);
    }

    [UnitTheory]
    [InlineData(true, null)]
    [InlineData(true, "")]
    [InlineData(false, null)]
    [InlineData(false, "")]
    public async Task GivenAnAnswerWithoutAToken_WhenTheAccountIsClosed_ThenTheClosureIsUnavailable(bool restricted,
        string? token)
    {
        // Arrange
        _bed.HeimdallSignsIn(SignInTestBed.SignedIn(token, restricted));

        // Act
        var output = await Handler().HandleAsync(WithPassword());

        // Assert
        IsRefused(output, AccountMessages.CloseUnavailable);
    }

    /// <summary>What the subject-rights-only token Heimdall answered a restricted identity with reads as.</summary>
    private void SubjectRightsTokenReads(HeimdallTokenReading reading) =>
        _bed.Tokens.Setup(x => x.ReadSubjectRightsAsync(SignInTestBed.HeimdallToken, It.IsAny<CancellationToken>()))
            .ReturnsAsync(reading);

    private static HeimdallTokenReading SubjectRightsOf(Guid identityId) =>
        HeimdallTokenReading.Trusted(new HeimdallIdentity(identityId, HeimdallRole.User));

    [UnitFact]
    public async Task GivenARestrictedIdentityWithItsSubjectRightsToken_WhenThePasswordIsGiven_ThenTheAccountIsClosed()
    {
        // Arrange
        _bed.HeimdallSignsIn(SignInTestBed.SignedIn(SignInTestBed.HeimdallToken, restricted: true));
        SubjectRightsTokenReads(SubjectRightsOf(SignInTestBed.Person));

        // Act
        var output = await Handler().HandleAsync(WithPassword());

        // Assert
        IsClosed(output);
        OnlyTheAccountIsGone();
        Assert.Equal(["cancel", "delete", "erase", "close-connections"], _steps);
        _bed.Tokens.Verify(x => x.ReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _bed.NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenARestrictedIdentityWithItsSubjectRightsToken_WhenTheChallengeIsAnswered_ThenTheAccountIsClosed()
    {
        // Arrange
        _bed.HeimdallVerifies(SignInTestBed.SignedIn(SignInTestBed.HeimdallToken, restricted: true));
        SubjectRightsTokenReads(SubjectRightsOf(SignInTestBed.Person));

        // Act
        var output = await Handler().HandleAsync(WithCode());

        // Assert
        IsClosed(output);
        OnlyTheAccountIsGone();
    }

    [UnitFact]
    public async Task GivenARestrictedGoogleIdentityWithItsSubjectRightsToken_WhenGoogleConfirms_ThenTheAccountIsClosed()
    {
        // Arrange
        _bed.HeimdallSignsInWithGoogle(SignInTestBed.SignedIn(SignInTestBed.HeimdallToken, restricted: true));
        SubjectRightsTokenReads(SubjectRightsOf(SignInTestBed.Person));

        // Act
        var output = await Handler().HandleAsync(WithGoogle());

        // Assert
        IsClosed(output);
        OnlyTheAccountIsGone();
    }

    [UnitTheory]
    [InlineData(HeimdallTokenTrust.Trusted)]
    [InlineData(HeimdallTokenTrust.OutsideScope)]
    public async Task GivenARestrictedIdentitysTokenOfAnotherIdentity_WhenTheAccountIsClosed_ThenItIsRefusedAsWrongIdentity(
        HeimdallTokenTrust trust)
    {
        // Arrange
        _bed.HeimdallSignsIn(SignInTestBed.SignedIn(SignInTestBed.HeimdallToken, restricted: true));
        SubjectRightsTokenReads(trust == HeimdallTokenTrust.Trusted
            ? SubjectRightsOf(s_otherPerson)
            : HeimdallTokenReading.OutsideScope);

        // Act
        var output = await Handler().HandleAsync(WithPassword());

        // Assert
        IsRefused(output, AccountMessages.CloseWrongIdentity);
    }

    [UnitFact]
    public async Task GivenARestrictedAnswerWhoseTokenIsNoSubjectRightsToken_WhenTheAccountIsClosed_ThenTheClosureIsUnavailable()
    {
        // Arrange: a full token, say, read where a subject-rights-only one was promised.
        _bed.HeimdallSignsIn(SignInTestBed.SignedIn(SignInTestBed.HeimdallToken, restricted: true));
        SubjectRightsTokenReads(HeimdallTokenReading.Untrusted);

        // Act
        var output = await Handler().HandleAsync(WithPassword());

        // Assert
        IsRefused(output, AccountMessages.CloseUnavailable);
        _bed.Tokens.Verify(x => x.ReadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [UnitFact]
    public async Task GivenAnUnrestrictedAnswer_WhenTheAccountIsClosed_ThenTheTokenIsNeverReadAsASubjectRightsToken()
    {
        // Arrange: the full token's reading refuses a subject-rights-only token, so one passed off as full fails here.
        _bed.TokenReads(HeimdallTokenReading.Untrusted);

        // Act
        var output = await Handler().HandleAsync(WithPassword());

        // Assert
        IsRefused(output, AccountMessages.CloseUnavailable);
        _bed.Tokens.Verify(x => x.ReadSubjectRightsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [UnitTheory]
    [InlineData(HeimdallFailure.Unavailable)]
    [InlineData(HeimdallFailure.UnexpectedResponse)]
    public async Task GivenHeimdallUnavailable_WhenThePasswordIsGiven_ThenTheClosureIsUnavailableAndNothingIsDeleted(
        HeimdallFailure failure)
    {
        // Arrange
        _bed.HeimdallSignsIn(SignInTestBed.Failed(failure));

        // Act
        var output = await Handler().HandleAsync(WithPassword());

        // Assert
        IsRefused(output, AccountMessages.CloseUnavailable);
        Assert.Equal(503, AccountMessageMap.Statuses[AccountMessages.CloseUnavailable]);
        _bed.NothingSecretWasLogged();
    }

    [UnitTheory]
    [InlineData(500)]
    [InlineData(400)]
    [InlineData(403)]
    public async Task GivenHeimdallAnsweringOutsideItsContract_WhenThePasswordIsGiven_ThenTheClosureIsUnavailable(
        int status)
    {
        // Arrange
        _bed.HeimdallSignsIn(SignInTestBed.Refused(status, "Something else."));

        // Act
        var output = await Handler().HandleAsync(WithPassword());

        // Assert
        IsRefused(output, AccountMessages.CloseUnavailable);
    }

    [UnitFact]
    public async Task GivenHeimdallUnavailable_WhenTheChallengeIsAnswered_ThenTheClosureIsUnavailable()
    {
        // Arrange
        _bed.HeimdallVerifies(SignInTestBed.Failed(HeimdallFailure.Unavailable));

        // Act
        var output = await Handler().HandleAsync(WithCode());

        // Assert
        IsRefused(output, AccountMessages.CloseUnavailable);
    }

    [UnitFact]
    public async Task GivenHeimdallAnsweringTheChallengeOutsideItsContract_WhenItIsAnswered_ThenTheClosureIsUnavailable()
    {
        // Arrange
        _bed.HeimdallVerifies(SignInTestBed.Refused(401, "Something else."));

        // Act
        var output = await Handler().HandleAsync(WithCode());

        // Assert
        IsRefused(output, AccountMessages.CloseUnavailable);
    }

    [UnitFact]
    public async Task GivenHeimdallUnavailable_WhenTheGoogleTokenIsGiven_ThenTheClosureIsUnavailable()
    {
        // Arrange
        _bed.HeimdallSignsInWithGoogle(SignInTestBed.Failed(HeimdallFailure.Unavailable));

        // Act
        var output = await Handler().HandleAsync(WithGoogle());

        // Assert
        IsRefused(output, AccountMessages.CloseUnavailable);
    }

    [UnitFact]
    public async Task GivenHeimdallLimitingAttempts_WhenThePasswordIsGiven_ThenItIsRefusedWithHeimdallsWait()
    {
        // Arrange
        _bed.HeimdallSignsIn(HeimdallResult<HeimdallAnswer<HeimdallSignIn>>.Answer(429,
            new HeimdallAnswer<HeimdallSignIn>(null), TimeSpan.FromSeconds(30)));

        // Act
        var output = await Handler().HandleAsync(WithPassword());

        // Assert
        IsRefused(output, IdentityMessages.TooManyAttempts);
        Assert.Equal(TimeSpan.FromSeconds(30), Assert.IsAssignableFrom<IRateLimitedOutput>(output).RetryAfter);
    }

    [UnitFact]
    public async Task GivenHeimdallLimitingAttempts_WhenTheChallengeIsAnswered_ThenItIsRefusedForTooManyAttempts()
    {
        // Arrange
        _bed.HeimdallVerifies(SignInTestBed.Refused(429));

        // Act
        var output = await Handler().HandleAsync(WithCode());

        // Assert
        IsRefused(output, IdentityMessages.TooManyAttempts);
    }

    [UnitFact]
    public async Task GivenHeimdallLimitingAttempts_WhenTheGoogleTokenIsGiven_ThenItIsRefusedForTooManyAttempts()
    {
        // Arrange
        _bed.HeimdallSignsInWithGoogle(SignInTestBed.Refused(429));

        // Act
        var output = await Handler().HandleAsync(WithGoogle());

        // Assert
        IsRefused(output, IdentityMessages.TooManyAttempts);
    }

    [UnitFact]
    public async Task GivenAGoogleTokenWithoutASubject_WhenTheAccountIsClosed_ThenGoogleSignInFailedAndHeimdallIsNotAsked()
    {
        // Act
        var output = await Handler().HandleAsync(WithGoogle(SignInCommands.GoogleIdToken(null)));

        // Assert
        IsRefused(output, AccountMessages.CloseGoogleFailed);
        HeimdallWasNotAsked();
    }

    [UnitFact]
    public async Task GivenAGoogleTokenHeimdallDoesNotAccept_WhenTheAccountIsClosed_ThenGoogleSignInFailed()
    {
        // Arrange
        _bed.HeimdallSignsInWithGoogle(SignInTestBed.Refused(401, "Google authentication failed."));

        // Act
        var output = await Handler().HandleAsync(WithGoogle());

        // Assert
        IsRefused(output, AccountMessages.CloseGoogleFailed);
    }

    [UnitTheory]
    [InlineData(403, GoogleSignInCommandHandler.RegistrationByInvitationOnly)]
    [InlineData(403, GoogleSignInCommandHandler.GoogleEmailNotVerified)]
    [InlineData(400, GoogleSignInCommandHandler.InvitationCodeInvalid)]
    [InlineData(409, "A person with this email already exists.")]
    public async Task GivenAGoogleAccountHeimdallKnowsNoGoogleUserFor_WhenTheAccountIsClosed_ThenItIsNotTheAccountsIdentity(
        int status, string error)
    {
        // Arrange
        _bed.HeimdallSignsInWithGoogle(SignInTestBed.Refused(status, error));

        // Act
        var output = await Handler().HandleAsync(WithGoogle());

        // Assert
        IsRefused(output, AccountMessages.CloseWrongIdentity);
    }

    [UnitFact]
    public async Task GivenGoogleSignInTurnedOffForTheScope_WhenTheGoogleTokenIsGiven_ThenTheClosureIsUnavailable()
    {
        // Arrange
        _bed.HeimdallSignsInWithGoogle(SignInTestBed.Refused(403, "Google sign-in is not available for this scope."));

        // Act
        var output = await Handler().HandleAsync(WithGoogle());

        // Assert
        IsRefused(output, AccountMessages.CloseUnavailable);
    }

    [UnitFact]
    public async Task GivenTheSubscriptionCannotBeCancelled_WhenTheAccountIsClosed_ThenNothingIsDeleted()
    {
        // Arrange
        _subscriptions.Setup(x => x.CancelAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback(() => _steps.Add("cancel")).ReturnsAsync(false);

        // Act
        var output = await Handler().HandleAsync(WithPassword());

        // Assert
        Assert.Equal([AccountMessages.CloseUnavailable], output.Errors);
        Assert.Equal(["cancel"], _steps);
        Assert.Equal(2, _bed.Accounts.Query().Count());
        _connections.Verify(x => x.CloseAccountAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [UnitFact]
    public async Task GivenTheCancellationThrows_WhenTheAccountIsClosed_ThenNothingIsDeletedAndOnlyTheFailuresTypeIsLogged()
    {
        // Arrange
        _subscriptions.Setup(x => x.CancelAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException($"The provider refused {SignInCommands.Password}"));

        // Act
        var output = await Handler().HandleAsync(WithPassword());

        // Assert
        Assert.Equal([AccountMessages.CloseUnavailable], output.Errors);
        Assert.Equal(2, _bed.Accounts.Query().Count());
        Assert.Contains(_bed.Logs.Entries, entry => entry.ToString().Contains(nameof(HttpRequestException)));
        _bed.NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenTheRecordsCannotBeDeleted_WhenTheAccountIsClosed_ThenTheClosureIsUnavailableAndNothingElseHappens()
    {
        // Arrange
        _accounts.DeleteError = RelationalErrors.TransientMessage;

        // Act
        var output = await Handler().HandleAsync(WithPassword());

        // Assert
        Assert.Equal([AccountMessages.CloseUnavailable], output.Errors);
        Assert.Equal(["cancel", "delete"], _steps);
        Assert.Equal(2, _bed.Accounts.Query().Count());
    }

    [UnitFact]
    public async Task GivenAnotherDeviceClosedTheAccountMeanwhile_WhenItsDeletionConflicts_ThenTheAccountReadsAsClosed()
    {
        // Arrange
        _accounts.DeleteError = RelationalErrors.ConcurrencyMessage;

        // Act
        var output = await Handler().HandleAsync(WithPassword());

        // Assert
        IsClosed(output);
        Assert.Equal(["cancel", "delete", "erase", "close-connections"], _steps);
    }

    [UnitFact]
    public async Task GivenTheContentsOrTheConnectionsFailAfterTheDeletion_WhenTheAccountIsClosed_ThenItStaysClosed()
    {
        // Arrange
        _contents.Setup(x => x.EraseAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("disk"));
        _connections.Setup(x => x.CloseAccountAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("hub"));

        // Act
        var output = await Handler().HandleAsync(WithPassword());

        // Assert
        IsClosed(output);
        Assert.Equal([_otherAccount], _bed.Accounts.Query());
        Assert.Contains(_bed.Logs.Entries, entry => entry.ToString().Contains(nameof(IOException)));
        Assert.Contains(_bed.Logs.Entries, entry => entry.ToString().Contains(nameof(InvalidOperationException)));
    }
}
