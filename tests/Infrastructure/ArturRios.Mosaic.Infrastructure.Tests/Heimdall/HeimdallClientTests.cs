using System.Net;
using System.Text.Json;
using ArturRios.Mosaic.Infrastructure.Heimdall;
using ArturRios.Mosaic.Infrastructure.Tests.Support;
using ArturRios.Mosaic.Shared.Health;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Logging;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Infrastructure.Tests.Heimdall;

public class HeimdallClientTests
{
    private const string SecretInBody = "a-password-that-must-never-be-logged";

    private sealed record Answer(string Value);

    private readonly RecordingLoggerProvider _logs = new();

    private static readonly Guid s_scope = Guid.Parse(TestSettings.ScopeId);

    private HeimdallClient Client(StubHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("http://heimdall.test/") },
            new HeimdallOptions { ScopeId = s_scope },
            new LoggerFactory([_logs]).CreateLogger<HeimdallClient>());

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static JsonElement BodyOf(StubHandler handler) =>
        JsonDocument.Parse(handler.RequestBodies.Single()!).RootElement;

    private Task<HeimdallResult<Answer>> Send(StubHandler handler) =>
        Client(handler).SendAsync<Answer>(HttpMethod.Post, "api/auth/login", new { password = SecretInBody }, "login",
            TestContext.Current.CancellationToken);

    [UnitTheory]
    [InlineData(HttpStatusCode.OK, HealthStatuses.Healthy)]
    [InlineData(HttpStatusCode.ServiceUnavailable, HealthStatuses.Degraded)]
    [InlineData(HttpStatusCode.InternalServerError, HealthStatuses.Unhealthy)]
    [InlineData(HttpStatusCode.Found, HealthStatuses.Unhealthy)]
    public async Task GivenHeimdallsReadinessAnswer_WhenReadinessIsChecked_ThenItMapsToAHealthStatus(
        HttpStatusCode answer, string expected)
    {
        // Arrange
        var handler = new StubHandler(answer);

        // Act
        var status = await Client(handler).CheckReadinessAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(expected, status);
        Assert.Equal(new Uri("http://heimdall.test/healthcheck/ready"), Assert.Single(handler.Requests).RequestUri);
    }

    [UnitTheory]
    [MemberData(nameof(TransportFailures))]
    public async Task GivenHeimdallUnreachable_WhenReadinessIsChecked_ThenItIsUnhealthy(Exception failure)
    {
        // Arrange
        var handler = StubHandler.Throwing(failure);

        // Act
        var status = await Client(handler).CheckReadinessAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HealthStatuses.Unhealthy, status);
    }

    public static TheoryData<Exception> TransportFailures() =>
    [
        new HttpRequestException("Connection refused"),
        new TaskCanceledException("The request timed out")
    ];

    [UnitTheory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task GivenAnAnswerWithinHeimdallsContract_WhenSent_ThenTheStatusAndBodyAreReturned(HttpStatusCode code)
    {
        // Arrange
        var handler = new StubHandler(code, """{"value":"answered"}""");

        // Act
        var result = await Send(handler);

        // Assert
        Assert.True(result.Answered);
        Assert.Equal((int)code, result.StatusCode);
        Assert.Equal(new Answer("answered"), result.Body);
        Assert.Equal(HttpMethod.Post, handler.Requests[0].Method);
        Assert.Equal(new Uri("http://heimdall.test/api/auth/login"), handler.Requests[0].RequestUri);
        Assert.Contains(SecretInBody, handler.RequestBodies[0]);
    }

    [UnitFact]
    public async Task GivenAnEmptyBody_WhenSent_ThenTheStatusIsReturnedWithoutABody()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.NoContent);

        // Act
        var result = await Send(handler);

        // Assert
        Assert.True(result.Answered);
        Assert.Equal(204, result.StatusCode);
        Assert.Null(result.Body);
    }

    [UnitFact]
    public async Task GivenNoPayload_WhenSent_ThenTheRequestHasNoBody()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.OK, """{"value":"answered"}""");

        // Act
        await Client(handler).SendAsync<Answer>(HttpMethod.Get, "api/about", null, "about",
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(handler.RequestBodies[0]);
    }

    [UnitTheory]
    [InlineData(HttpStatusCode.InternalServerError, HeimdallFailure.Unavailable)]
    [InlineData(HttpStatusCode.ServiceUnavailable, HeimdallFailure.Unavailable)]
    [InlineData(HttpStatusCode.Found, HeimdallFailure.UnexpectedResponse)]
    [InlineData(HttpStatusCode.TemporaryRedirect, HeimdallFailure.UnexpectedResponse)]
    [InlineData(HttpStatusCode.Continue, HeimdallFailure.UnexpectedResponse)]
    public async Task GivenAnAnswerOutsideHeimdallsContract_WhenSent_ThenItFailsClosed(
        HttpStatusCode code, HeimdallFailure expected)
    {
        // Arrange
        var handler = new StubHandler(code, """{"value":"answered"}""");

        // Act
        var result = await Send(handler);

        // Assert
        Assert.False(result.Answered);
        Assert.Equal(expected, result.Failure);
        Assert.Equal(0, result.StatusCode);
        Assert.Null(result.Body);
    }

    [UnitTheory]
    [MemberData(nameof(TransportFailures))]
    public async Task GivenHeimdallUnreachable_WhenSent_ThenItIsUnavailable(Exception failure)
    {
        // Arrange
        var handler = StubHandler.Throwing(failure);

        // Act
        var result = await Send(handler);

        // Assert
        Assert.Equal(HeimdallFailure.Unavailable, result.Failure);
    }

    [UnitFact]
    public async Task GivenABodyLargerThanTheBound_WhenSent_ThenItIsAnUnexpectedResponse()
    {
        // Arrange
        var oversized = $$"""{"value":"{{new string('x', (int)HeimdallOptions.MaximumResponseBytes)}}"}""";
        var handler = new StubHandler(HttpStatusCode.OK, oversized);

        // Act
        var result = await Send(handler);

        // Assert
        Assert.Equal(HeimdallFailure.UnexpectedResponse, result.Failure);
    }

    [UnitFact]
    public async Task GivenABodyThatIsNotTheExpectedJson_WhenSent_ThenItIsAnUnexpectedResponse()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.OK, "<html>a proxy's error page</html>");

        // Act
        var result = await Send(handler);

        // Assert
        Assert.Equal(HeimdallFailure.UnexpectedResponse, result.Failure);
    }

    [UnitFact]
    public async Task GivenABodyThatBreaksOffWhileRead_WhenSent_ThenItIsUnavailable()
    {
        // Arrange
        var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new BrokenStream())
        }));

        // Act
        var result = await Send(handler);

        // Assert
        Assert.Equal(HeimdallFailure.Unavailable, result.Failure);
    }

    [UnitFact]
    public async Task GivenAFailedCall_WhenItIsLogged_ThenTheLogHasTheOperationButNeitherBody()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.InternalServerError, $$"""{"echo":"{{SecretInBody}}"}""");

        // Act
        await Send(handler);

        // Assert
        var entry = Assert.Single(_logs.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("login", entry.Message);
        Assert.DoesNotContain(SecretInBody, entry.Message);
    }

    [UnitFact]
    public void GivenAFailedResult_WhenMadeWithoutAFailure_ThenItIsRefused()
    {
        // Arrange
        var failure = HeimdallFailure.None;

        // Act
        var making = () => HeimdallResult<Answer>.Failed(failure);

        // Assert
        Assert.Throws<ArgumentException>(making);
    }

    [UnitFact]
    public async Task GivenAnInvitationCode_WhenChecked_ThenItIsSentInMosaicsScopeAndTheAnswerIsRead()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.OK,
            """{"data":{"valid":true,"expiresAt":"2026-12-10T00:00:00Z"},"messages":[],"errors":[],"success":true}""");

        // Act
        var result = await Client(handler).CheckInvitationAsync("ABCD-EFGH-IJKL", Token);

        // Assert
        Assert.Equal(200, result.StatusCode);
        Assert.True(result.Body!.Data!.Valid);
        Assert.Equal(HttpMethod.Post, handler.Requests[0].Method);
        Assert.Equal(new Uri("http://heimdall.test/api/auth/invitations/check"), handler.Requests[0].RequestUri);
        var body = BodyOf(handler);
        Assert.Equal("ABCD-EFGH-IJKL", body.GetProperty("code").GetString());
        Assert.Equal(s_scope, body.GetProperty("scopeId").GetGuid());
    }

    [UnitFact]
    public async Task GivenARegistration_WhenRelayed_ThenItIsSentInMosaicsScopeAndTheNewIdentityIsRead()
    {
        // Arrange
        var person = Guid.NewGuid();
        var handler = new StubHandler(HttpStatusCode.Created,
            $$"""{"data":{"personId":"{{person}}"},"messages":["Your account is ready. You can sign in now."],"errors":[]}""");
        var request = new HeimdallRegistrationRequest("Ada", "ada@example.com", SecretInBody, "ABCD-EFGH-IJKL");

        // Act
        var result = await Client(handler).RegisterAsync(request, Token);

        // Assert
        Assert.Equal(201, result.StatusCode);
        Assert.Equal(person, result.Body!.Data!.PersonId);
        Assert.Equal(new Uri("http://heimdall.test/api/auth/register"), handler.Requests[0].RequestUri);
        var body = BodyOf(handler);
        Assert.Equal("Ada", body.GetProperty("name").GetString());
        Assert.Equal("ada@example.com", body.GetProperty("email").GetString());
        Assert.Equal(SecretInBody, body.GetProperty("password").GetString());
        Assert.Equal("ABCD-EFGH-IJKL", body.GetProperty("invitationCode").GetString());
        Assert.Equal(s_scope, body.GetProperty("scopeId").GetGuid());
    }

    [UnitFact]
    public async Task GivenASignIn_WhenRelayed_ThenItIsSentInMosaicsScopeAndTheTokenIsRead()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.OK,
            """{"data":{"token":"a.b.c","expiresAt":"2026-12-04T13:00:00Z","requiresTwoFactor":false,"processingRestricted":false}}""");

        // Act
        var result = await Client(handler).SignInAsync("ada@example.com", SecretInBody, Token);

        // Assert
        Assert.Equal(new HeimdallSignIn("a.b.c", false, false), result.Body!.Data);
        Assert.Equal(new Uri("http://heimdall.test/api/auth/login"), handler.Requests[0].RequestUri);
        var body = BodyOf(handler);
        Assert.Equal("ada@example.com", body.GetProperty("email").GetString());
        Assert.Equal(SecretInBody, body.GetProperty("password").GetString());
        Assert.Equal(s_scope, body.GetProperty("scopeId").GetGuid());
    }

    [UnitFact]
    public async Task GivenASignInOfAnIdentityWithTwoFactor_WhenRelayed_ThenTheChallengeAndItsMethodsAreRead()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.OK,
            """{"data":{"token":null,"requiresTwoFactor":true,"challengeToken":"challenge.token","availableMethods":["App","Email"],"processingRestricted":false},"messages":["Two-factor verification required."]}""");

        // Act
        var result = await Client(handler).SignInAsync("ada@example.com", SecretInBody, Token);

        // Assert
        var answer = result.Body!.Data!;
        Assert.True(answer.RequiresTwoFactor);
        Assert.Null(answer.Token);
        Assert.Equal("challenge.token", answer.ChallengeToken);
        Assert.Equal(["App", "Email"], answer.AvailableMethods);
    }

    [UnitFact]
    public async Task GivenAChallengeCode_WhenRelayed_ThenTheChallengeAndTheCodeAreSentAndTheTokenIsRead()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.OK,
            """{"data":{"token":"a.b.c","expiresAt":"2026-12-04T13:00:00Z","emailVerified":true,"processingRestricted":false},"messages":["Two-factor verification successful."]}""");
        var request = new HeimdallTwoFactorRequest("challenge.token", "123456", null);

        // Act
        var result = await Client(handler).VerifyTwoFactorAsync(request, Token);

        // Assert
        Assert.Equal(200, result.StatusCode);
        Assert.Equal(new HeimdallSignIn("a.b.c", false, false), result.Body!.Data);
        Assert.Equal(HttpMethod.Post, handler.Requests[0].Method);
        Assert.Equal(new Uri("http://heimdall.test/api/auth/2fa/verify"), handler.Requests[0].RequestUri);
        var body = BodyOf(handler);
        Assert.Equal("challenge.token", body.GetProperty("challengeToken").GetString());
        Assert.Equal("123456", body.GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("recoveryCode").ValueKind);
    }

    [UnitFact]
    public async Task GivenARecoveryCode_WhenRelayed_ThenItIsSentInsteadOfACode()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.Unauthorized,
            """{"data":null,"errors":["The code or recovery code is missing, incorrect, or already used."]}""");
        var request = new HeimdallTwoFactorRequest("challenge.token", null, "ABCD-EFGH-IJKL-MNOP");

        // Act
        var result = await Client(handler).VerifyTwoFactorAsync(request, Token);

        // Assert
        Assert.Equal(401, result.StatusCode);
        Assert.Equal(["The code or recovery code is missing, incorrect, or already used."], result.Body!.ErrorList);
        var body = BodyOf(handler);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("code").ValueKind);
        Assert.Equal("ABCD-EFGH-IJKL-MNOP", body.GetProperty("recoveryCode").GetString());
    }

    [UnitFact]
    public async Task GivenAGoogleSignIn_WhenRelayed_ThenTheTokenNonceAndCodeAreSentInMosaicsScopeAndTheTokenIsRead()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.OK,
            """{"data":{"token":"a.b.c","expiresAt":"2026-12-04T13:00:00Z","emailVerified":true,"processingRestricted":false},"messages":["Google sign-in successful."]}""");
        var request = new HeimdallGoogleSignInRequest("google.id.token", "the-nonce", "MOSA-ICIN-VITE");

        // Act
        var result = await Client(handler).GoogleSignInAsync(request, Token);

        // Assert
        Assert.Equal(200, result.StatusCode);
        Assert.Equal(new HeimdallSignIn("a.b.c", false, false), result.Body!.Data);
        Assert.Equal(HttpMethod.Post, handler.Requests[0].Method);
        Assert.Equal(new Uri("http://heimdall.test/api/auth/google"), handler.Requests[0].RequestUri);
        var body = BodyOf(handler);
        Assert.Equal(s_scope, body.GetProperty("scopeId").GetGuid());
        Assert.Equal("google.id.token", body.GetProperty("idToken").GetString());
        Assert.Equal("the-nonce", body.GetProperty("nonce").GetString());
        Assert.Equal("MOSA-ICIN-VITE", body.GetProperty("invitationCode").GetString());
    }

    [UnitFact]
    public async Task GivenAGoogleSignInWithoutACode_WhenRelayed_ThenTheCodeIsSentAsNull()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.Forbidden,
            """{"data":null,"errors":["This scope accepts registrations by invitation only."]}""");

        // Act
        var result = await Client(handler)
            .GoogleSignInAsync(new HeimdallGoogleSignInRequest("google.id.token", "the-nonce", null), Token);

        // Assert
        Assert.Equal(403, result.StatusCode);
        Assert.Equal(["This scope accepts registrations by invitation only."], result.Body!.ErrorList);
        Assert.Equal(JsonValueKind.Null, BodyOf(handler).GetProperty("invitationCode").ValueKind);
    }

    [UnitFact]
    public async Task GivenAChallenge_WhenItsEmailCodeIsResent_ThenOnlyTheChallengeIsSent()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.OK,
            """{"data":null,"messages":["If the challenge is still valid, a new code has been sent."]}""");

        // Act
        var result = await Client(handler).ResendTwoFactorCodeAsync("challenge.token", Token);

        // Assert
        Assert.Equal(200, result.StatusCode);
        Assert.Equal(new Uri("http://heimdall.test/api/auth/2fa/challenge/resend"), handler.Requests[0].RequestUri);
        var body = BodyOf(handler);
        Assert.Equal("challenge.token", body.GetProperty("challengeToken").GetString());
        Assert.Single(body.EnumerateObject());
    }

    [UnitFact]
    public async Task GivenAPasswordRecovery_WhenRelayed_ThenTheEmailIsSentInMosaicsScope()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.OK,
            """{"data":{},"messages":["If the email exists, a reset link has been sent."]}""");

        // Act
        var result = await Client(handler).RequestPasswordResetAsync("ada@example.com", Token);

        // Assert
        Assert.Equal(200, result.StatusCode);
        Assert.Equal(new Uri("http://heimdall.test/api/auth/password-recovery"), handler.Requests[0].RequestUri);
        var body = BodyOf(handler);
        Assert.Equal("ada@example.com", body.GetProperty("email").GetString());
        Assert.Equal(s_scope, body.GetProperty("scopeId").GetGuid());
        Assert.Equal(2, body.EnumerateObject().Count());
    }

    [UnitFact]
    public async Task GivenAnAdministratorsSignIn_WhenRelayed_ThenItIsSentWithoutAScopeAndTheTokenIsRead()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.OK,
            """{"data":{"token":"a.b.c","expiresAt":"2026-12-04T13:00:00Z","requiresTwoFactor":false,"processingRestricted":false}}""");

        // Act
        var result = await Client(handler).SignInAdminAsync("owner@example.com", SecretInBody, Token);

        // Assert
        Assert.Equal(new HeimdallSignIn("a.b.c", false, false), result.Body!.Data);
        Assert.Equal(new Uri("http://heimdall.test/api/auth/login"), handler.Requests[0].RequestUri);
        var body = BodyOf(handler);
        Assert.Equal("owner@example.com", body.GetProperty("email").GetString());
        Assert.Equal(SecretInBody, body.GetProperty("password").GetString());
        Assert.False(body.TryGetProperty("scopeId", out _));
        Assert.Equal(2, body.EnumerateObject().Count());
    }

    [UnitFact]
    public async Task GivenTheOwnersPasswordRecovery_WhenRelayed_ThenItIsSentForTheScopeAdminOfMosaicsScope()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.OK,
            """{"data":{},"messages":["If the email exists, a reset link has been sent."]}""");

        // Act
        var result = await Client(handler).RequestOwnerPasswordResetAsync("owner@example.com", Token);

        // Assert
        Assert.Equal(200, result.StatusCode);
        Assert.Equal(new Uri("http://heimdall.test/api/auth/password-recovery"), handler.Requests[0].RequestUri);
        var body = BodyOf(handler);
        Assert.Equal("owner@example.com", body.GetProperty("email").GetString());
        Assert.Equal(s_scope, body.GetProperty("scopeId").GetGuid());
        Assert.True(body.GetProperty("scopeAdmin").GetBoolean());
        Assert.Equal(3, body.EnumerateObject().Count());
    }

    [UnitFact]
    public async Task GivenAPasswordReset_WhenRelayed_ThenOnlyTheTokenAndTheNewPasswordAreSent()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.OK,
            """{"data":{},"messages":["Password reset successfully."]}""");

        // Act
        var result = await Client(handler).ResetPasswordAsync("reset-token", SecretInBody, Token);

        // Assert
        Assert.Equal(200, result.StatusCode);
        Assert.Equal(new Uri("http://heimdall.test/api/auth/password-reset"), handler.Requests[0].RequestUri);
        var body = BodyOf(handler);
        Assert.Equal("reset-token", body.GetProperty("token").GetString());
        Assert.Equal(SecretInBody, body.GetProperty("newPassword").GetString());
        Assert.Equal(2, body.EnumerateObject().Count());
    }

    private static readonly Guid s_identity = Guid.Parse("0c8f5a2e-7b1d-4e3a-9f6c-2d4b8a1e5c7f");

    [UnitFact]
    public async Task GivenAPersonsToken_WhenItsOwnProfileIsRead_ThenTheirRecordIsAskedForWithTheTokenAndItsNameEmailAndVerificationRead()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.OK,
            """{"data":{"id":"0c8f5a2e-7b1d-4e3a-9f6c-2d4b8a1e5c7f","name":"Ada Lovelace","email":"ada@example.com","emailVerified":true,"role":3}}""");

        // Act
        var result = await Client(handler).ReadOwnProfileAsync(SecretInBody, HeimdallIdentityKind.Person, s_identity, Token);

        // Assert
        Assert.Equal(new HeimdallProfile("Ada Lovelace", "ada@example.com", true), result.Body!.Data);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(new Uri($"http://heimdall.test/api/persons/{s_identity}"), request.RequestUri);
        Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
        Assert.Equal(SecretInBody, request.Headers.Authorization.Parameter);
        Assert.Null(handler.RequestBodies.Single());
    }

    [UnitFact]
    public async Task GivenAGoogleUsersToken_WhenItsOwnProfileIsRead_ThenTheirRecordInMosaicsScopeIsAskedFor()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.OK,
            """{"data":{"id":"0c8f5a2e-7b1d-4e3a-9f6c-2d4b8a1e5c7f","googleId":"g-1","name":"Grace Hopper","email":"grace@example.com","emailVerified":false}}""");

        // Act
        var result = await Client(handler).ReadOwnProfileAsync(SecretInBody, HeimdallIdentityKind.GoogleUser, s_identity,
            Token);

        // Assert
        Assert.Equal(new HeimdallProfile("Grace Hopper", "grace@example.com", false), result.Body!.Data);
        Assert.Equal(new Uri($"http://heimdall.test/api/scopes/{s_scope}/google-users/{s_identity}"),
            Assert.Single(handler.Requests).RequestUri);
    }

    [UnitFact]
    public async Task GivenHeimdallFailing_WhenAProfileIsRead_ThenItIsUnavailableAndTheLogHasNoToken()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.InternalServerError);

        // Act
        var result = await Client(handler).ReadOwnProfileAsync(SecretInBody, HeimdallIdentityKind.Person, s_identity, Token);

        // Assert
        Assert.Equal(HeimdallFailure.Unavailable, result.Failure);
        var entry = Assert.Single(_logs.Entries);
        Assert.DoesNotContain(SecretInBody, entry.ToString());
        Assert.DoesNotContain(s_identity.ToString(), entry.ToString());
    }

    [UnitFact]
    public async Task GivenAnErrorEnvelope_WhenRelayed_ThenItsErrorsAreRead()
    {
        // Arrange
        var handler = new StubHandler(HttpStatusCode.Conflict,
            """{"data":null,"errors":["This address already has an account. Sign in instead."]}""");
        var request = new HeimdallRegistrationRequest("Ada", "ada@example.com", SecretInBody, "ABCD-EFGH-IJKL");

        // Act
        var result = await Client(handler).RegisterAsync(request, Token);

        // Assert
        Assert.Equal(409, result.StatusCode);
        Assert.Null(result.Body!.Data);
        Assert.Equal(["This address already has an account. Sign in instead."], result.Body.ErrorList);
    }

    [UnitFact]
    public void GivenAnEnvelopeWithoutErrors_WhenItsErrorsAreRead_ThenThereAreNone()
    {
        // Arrange
        var answer = new HeimdallAnswer<HeimdallInvitationCheck>(new HeimdallInvitationCheck(true));

        // Act
        var errors = answer.ErrorList;

        // Assert
        Assert.Empty(errors);
    }

    [UnitFact]
    public async Task GivenHeimdallRefusesForTooManyAttempts_WhenSent_ThenItsRetryAfterIsKept()
    {
        // Arrange
        var handler = new StubHandler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Content = new StringContent("""{"data":null,"errors":["Too many requests."]}""")
            };
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(42));
            return Task.FromResult(response);
        });

        // Act
        var result = await Client(handler).CheckInvitationAsync("ABCD-EFGH-IJKL", Token);

        // Assert
        Assert.Equal(429, result.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(42), result.RetryAfter);
    }

    private sealed class BrokenStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("The connection was reset.");
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
