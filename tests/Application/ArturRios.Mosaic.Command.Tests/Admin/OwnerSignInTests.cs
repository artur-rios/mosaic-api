using ArturRios.Mosaic.Command.Handlers;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Util.Test.Attributes;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Admin;

/// <summary>
///     The Owner's sign-in (UC-02 and UC-04 preconditions of UC-77): an explicit choice on the sign-in and its
///     challenge's answer, relayed to Heimdall without a scope, and accepted only for a Scope Admin of Mosaic's scope;
///     never a fallback of a User's sign-in. The Owner's password recovery names Mosaic's scope as its Scope Admin's
///     (Heimdall FR-PR-09), so its link opens the app's reset page, as a User's does.
/// </summary>
public class OwnerSignInTests
{
    private static readonly HeimdallTokenReading s_owner =
        HeimdallTokenReading.Trusted(new HeimdallIdentity(SignInTestBed.Person, HeimdallRole.ScopeAdmin));

    private static readonly HeimdallTokenReading s_user =
        HeimdallTokenReading.Trusted(new HeimdallIdentity(SignInTestBed.Person, HeimdallRole.User));

    private readonly SignInTestBed _bed = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private SignInCommandHandler SignIn() =>
        new(_bed.Heimdall.Object, _bed.DeviceSignIn(), _bed.Limiter.Object, _bed.Logger<SignInCommandHandler>());

    private VerifyTwoFactorCommandHandler Verify() =>
        new(_bed.Heimdall.Object, _bed.DeviceSignIn(), _bed.Logger<VerifyTwoFactorCommandHandler>());

    private PasswordRecoveryCommandHandler Recovery() =>
        new(_bed.Heimdall.Object, _bed.Limiter.Object, _bed.Logger<PasswordRecoveryCommandHandler>());

    private GoogleSignInCommandHandler Google() =>
        new(_bed.Heimdall.Object, _bed.DeviceSignIn(), _bed.Limiter.Object, _bed.Logger<GoogleSignInCommandHandler>());

    private static HeimdallResult<HeimdallAnswer<object>> ResetRequested() =>
        HeimdallResult<HeimdallAnswer<object>>.Answer(200,
            new HeimdallAnswer<object>(null, Messages: ["If the email exists, a reset link has been sent."]));

    [UnitFact]
    public async Task GivenTheOwnersCredentials_WhenSigningInAsTheOwner_ThenHeimdallIsAskedWithoutAScopeAndTheDeviceIsSignedIn()
    {
        // Arrange
        _bed.TokenReads(s_owner);

        // Act
        var output = await SignIn().HandleAsync(SignInCommands.Valid(x => x.Owner = true), Token);

        // Assert
        Assert.True(output.Success, string.Join("; ", output.Errors));
        Assert.Equal([IdentityMessages.SignedIn], output.Messages);
        _bed.Heimdall.Verify(x => x.SignInAdminAsync(SignInCommands.Email, SignInCommands.Password,
            It.IsAny<CancellationToken>()), Times.Once);
        _bed.Heimdall.Verify(x => x.SignInAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        var account = Assert.Single(_bed.Accounts.Query());
        Assert.Equal(SignInTestBed.Person, account.HeimdallIdentityId);
        Assert.Equal(SignInTestBed.Profile.Email, account.Email);
        _bed.Limiter.Verify(x => x.TryAcquire(SignInCommandHandler.RateLimitScope, SignInCommands.Email));
        _bed.NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenAUsersToken_WhenSigningInAsTheOwner_ThenTheCredentialsAreWrongAndOnlyTheKindIsLogged()
    {
        // Arrange
        _bed.TokenReads(s_user);

        // Act
        var output = await SignIn().HandleAsync(SignInCommands.Valid(x => x.Owner = true), Token);

        // Assert
        Assert.Equal([IdentityMessages.CredentialsWrong], output.Errors);
        _bed.NothingWasCreated();
        Assert.Contains(_bed.Logs.Entries,
            entry => entry.ToString().Contains("an owner sign-in answered a token that is not a Scope Admin of Mosaic's scope"));
        _bed.NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenAScopeAdminOfAnotherScopeOrASystemAdmin_WhenSigningInAsTheOwner_ThenTheCredentialsAreWrong()
    {
        // Arrange
        _bed.TokenReads(HeimdallTokenReading.OutsideScope);

        // Act
        var output = await SignIn().HandleAsync(SignInCommands.Valid(x => x.Owner = true), Token);

        // Assert
        Assert.Equal([IdentityMessages.CredentialsWrong], output.Errors);
        _bed.NothingWasCreated();
    }

    [UnitFact]
    public async Task GivenTheOwnersToken_WhenSigningInAsAUser_ThenTheCredentialsAreWrongAndNoAdminSignInIsTried()
    {
        // Arrange
        _bed.TokenReads(s_owner);

        // Act
        var output = await SignIn().HandleAsync(SignInCommands.Valid(), Token);

        // Assert
        Assert.Equal([IdentityMessages.CredentialsWrong], output.Errors);
        _bed.Heimdall.Verify(x => x.SignInAdminAsync(It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.Never);
        _bed.NothingWasCreated();
    }

    [UnitFact]
    public async Task GivenAUserSignInHeimdallRefuses_WhenSigningIn_ThenItIsNeverRetriedAsTheOwners()
    {
        // Arrange
        _bed.HeimdallSignsIn(SignInTestBed.Refused(401, "Invalid credentials."));

        // Act
        var output = await SignIn().HandleAsync(SignInCommands.Valid(), Token);

        // Assert
        Assert.Equal([IdentityMessages.CredentialsWrong], output.Errors);
        _bed.Heimdall.Verify(x => x.SignInAdminAsync(It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [UnitFact]
    public async Task GivenTheOwnerWithTwoFactor_WhenSigningInAsTheOwner_ThenTheChallengeComesBack()
    {
        // Arrange
        _bed.HeimdallSignsInAsAdmin(SignInTestBed.Challenged(SignInCommands.ChallengeToken, "App"));

        // Act
        var output = await SignIn().HandleAsync(SignInCommands.Valid(x => x.Owner = true), Token);

        // Assert
        Assert.True(output.Data!.RequiresTwoFactor);
        Assert.Equal(SignInCommands.ChallengeToken, output.Data.ChallengeToken);
        _bed.NothingWasCreated();
    }

    [UnitTheory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task GivenTheOwnersToken_WhenTheChallengeIsAnswered_ThenTheDeviceIsSignedInOnlyOnTheOwnersPath(
        bool owner, bool signedIn)
    {
        // Arrange
        _bed.TokenReads(s_owner);

        // Act
        var output = await Verify().HandleAsync(SignInCommands.Verify(x => x.Owner = owner), Token);

        // Assert
        Assert.Equal(signedIn, output.Success);
        Assert.Equal(signedIn ? 1 : 0, _bed.Accounts.Query().Count());
    }

    [UnitFact]
    public async Task GivenAUsersToken_WhenTheOwnersChallengeIsAnswered_ThenTheCredentialsAreWrong()
    {
        // Arrange
        _bed.TokenReads(s_user);

        // Act
        var output = await Verify().HandleAsync(SignInCommands.Verify(x => x.Owner = true), Token);

        // Assert
        Assert.Equal([IdentityMessages.CredentialsWrong], output.Errors);
        _bed.NothingWasCreated();
    }

    [UnitFact]
    public async Task GivenTheOwnersEmail_WhenARecoveryIsAskedForAsTheOwner_ThenHeimdallIsAskedForTheScopeAdminAndTheAnswerIsAUsers()
    {
        // Arrange
        _bed.Heimdall.Setup(x => x.RequestOwnerPasswordResetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ResetRequested());

        // Act
        var output = await Recovery().HandleAsync(new PasswordRecoveryCommand
        {
            Email = $" {SignInCommands.Email} ",
            Owner = true
        }, Token);

        // Assert
        Assert.True(output.Success);
        Assert.Equal([IdentityMessages.PasswordResetRequested], output.Messages);
        _bed.Heimdall.Verify(x => x.RequestOwnerPasswordResetAsync(SignInCommands.Email, It.IsAny<CancellationToken>()),
            Times.Once);
        _bed.Heimdall.Verify(x => x.RequestPasswordResetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _bed.NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenTheOwnersFlag_WhenSigningInWithGoogle_ThenItIsRefusedAndHeimdallIsNotAsked()
    {
        // Act
        var output = await Google().HandleAsync(SignInCommands.Google(x => x.Owner = true), Token);

        // Assert
        Assert.Equal([IdentityMessages.OwnerSignsInWithPassword], output.Errors);
        _bed.Heimdall.Verify(x => x.GoogleSignInAsync(It.IsAny<HeimdallGoogleSignInRequest>(),
            It.IsAny<CancellationToken>()), Times.Never);
        _bed.NothingWasCreated();
    }
}
