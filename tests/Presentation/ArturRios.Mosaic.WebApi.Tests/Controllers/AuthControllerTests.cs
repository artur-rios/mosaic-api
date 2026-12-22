using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Sessions;
using ArturRios.Mosaic.Infrastructure.Heimdall;
using ArturRios.Mosaic.Infrastructure.Security;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.WebApi.Tests.Support;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Functional;
using ArturRios.Util.Test.Logging;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ArturRios.Mosaic.WebApi.Tests.Controllers;

/// <summary>
///     UC-01, UC-02, UC-03 and UC-04, end to end on the server: the app's side is played by the tests' requests,
///     Heimdall's by <see cref="FakeHeimdall" />, and the account, the device and its session land in the real database.
/// </summary>
public class AuthControllerTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private const string CheckRoute = "/api/auth/invitations/check";
    private const string RegisterRoute = "/api/auth/register";
    private const string SignInRoute = "/api/auth/login";
    private const string VerifyRoute = "/api/auth/2fa/verify";
    private const string ResendRoute = "/api/auth/2fa/challenge/resend";
    private const string GoogleRoute = "/api/auth/google";
    private const string Password = "correct horse battery staple";
    private const string CallerKey = "functional-tests-heimdall-trusted-caller-key";

    private static readonly string s_encryptionKey = Convert.ToBase64String(Enumerable.Repeat((byte)3, 32).ToArray());
    private static readonly string s_signingKey = Convert.ToBase64String(Enumerable.Repeat((byte)4, 32).ToArray());

    private readonly RecordingLoggerProvider _logs = new();

    private FakeHeimdall Heimdall => Fixture.Heimdall;

    private WebApiHost<Program> Start() => StartServer(options => options.LoggerProviders.Add(_logs));

    private static string NewEmail() => $"ada.{Guid.NewGuid():N}@example.com";

    private static Dictionary<string, object?> Registration(string email, string code = FakeHeimdall.ValidCode,
        string name = "Ada Lovelace", string password = Password) => new()
        {
            ["invitationCode"] = code,
            ["name"] = name,
            ["email"] = email,
            ["password"] = password,
            ["device"] = new Dictionary<string, object?>
            {
                ["name"] = "Ada's laptop",
                ["platform"] = "Linux",
                ["client"] = "App",
                ["encryptionPublicKey"] = s_encryptionKey,
                ["signingPublicKey"] = s_signingKey
            }
        };

    private static async Task<(HttpStatusCode Status, JsonElement Body, HttpResponseMessage Response)> PostAsync(
        WebApiHost<Program> server, string route, object body)
    {
        var response = await server.Client.PostAsJsonAsync(route, body, Token);
        var text = await response.Content.ReadAsStringAsync(Token);

        return (response.StatusCode, JsonDocument.Parse(text).RootElement, response);
    }

    private static List<string?> Errors(JsonElement body) =>
        [.. body.GetProperty("errors").EnumerateArray().Select(error => error.GetString())];

    private static Task<int> AccountsAsync(WebApiHost<Program> server) =>
        QueryDatabaseAsync(server, database => database.Accounts.CountAsync(Token));

    private void NothingSecretWasLogged(params string[] secrets)
    {
        foreach (var entry in _logs.Entries)
        {
            var text = entry.ToString();

            foreach (var secret in secrets.Append(Password).Append(FakeHeimdall.ValidCode).Append(s_encryptionKey))
            {
                Assert.DoesNotContain(secret, text);
            }
        }
    }

    [FunctionalFact]
    public async Task GivenAnInvitationLinksCode_WhenChecked_ThenItIsValidAndHeimdallWasAskedInMosaicsScope()
    {
        // Arrange
        var server = Start();

        // Act
        var (status, body, _) = await PostAsync(server, CheckRoute, new { code = FakeHeimdall.ValidCode });

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(body.GetProperty("data").GetProperty("valid").GetBoolean());
        var request = Assert.Single(Heimdall.Requests);
        Assert.Equal(FakeHeimdall.ScopeId.ToString(), request.Body.GetProperty("scopeId").GetString());
        Assert.False(request.Headers.ContainsKey(HeimdallCallerHeadersHandler.CallerKeyHeader));
        NothingSecretWasLogged();
    }

    [FunctionalFact]
    public async Task GivenAnInvalidCode_WhenChecked_ThenItIsNotValid()
    {
        // Arrange
        var server = Start();

        // Act
        var (status, body, _) = await PostAsync(server, CheckRoute, new { code = "NOPE-NOPE-NOPE" });

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.False(body.GetProperty("data").GetProperty("valid").GetBoolean());
    }

    [FunctionalFact]
    public async Task GivenACallerKey_WhenACodeIsChecked_ThenHeimdallIsToldTheEndUsersAddress()
    {
        // Arrange
        Env.Set(HeimdallOptions.CallerKeyVariable, CallerKey);
        var server = Start();
        var json = JsonSerializer.SerializeToUtf8Bytes(new { code = FakeHeimdall.ValidCode });

        // Act
        var context = await server.Server.SendAsync(request =>
        {
            request.Request.Method = HttpMethods.Post;
            request.Request.Path = CheckRoute;
            request.Request.ContentType = "application/json";
            request.Request.Body = new MemoryStream(json);
            request.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.9");
        }, Token);

        // Assert
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        var sent = Assert.Single(Heimdall.Requests);
        Assert.Equal(CallerKey, sent.Headers[HeimdallCallerHeadersHandler.CallerKeyHeader].ToString());
        Assert.Equal("203.0.113.9", sent.Headers[HeimdallCallerHeadersHandler.ClientAddressHeader].ToString());
        NothingSecretWasLogged(CallerKey);
    }

    [FunctionalFact]
    public async Task GivenHeimdallFailing_WhenACodeIsChecked_ThenTheCheckIsUnavailable503()
    {
        // Arrange
        Heimdall.CheckAnswer = () => Results.StatusCode(StatusCodes.Status500InternalServerError);
        var server = Start();

        // Act
        var (status, body, _) = await PostAsync(server, CheckRoute, new { code = FakeHeimdall.ValidCode });

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal([IdentityMessages.InvitationCheckUnavailable], Errors(body));
    }

    [FunctionalFact]
    public async Task GivenHeimdallRefusingForTooManyAttempts_WhenACodeIsChecked_ThenItIs429WithHeimdallsWait()
    {
        // Arrange
        Heimdall.CheckAnswer = () => new RetryAfterResult(FakeHeimdall.Errors(StatusCodes.Status429TooManyRequests,
            "Too many requests."), 37);
        var server = Start();

        // Act
        var (status, body, response) = await PostAsync(server, CheckRoute, new { code = FakeHeimdall.ValidCode });

        // Assert
        Assert.Equal(HttpStatusCode.TooManyRequests, status);
        Assert.Equal([IdentityMessages.TooManyAttempts], Errors(body));
        Assert.Equal(TimeSpan.FromSeconds(37), response.Headers.RetryAfter!.Delta);
    }

    [FunctionalFact]
    public async Task GivenAValidInvitation_WhenTheVisitorRegisters_ThenTheAccountDeviceAndSessionAreCreatedAndReturned()
    {
        // Arrange
        var server = Start();
        var email = NewEmail();

        // Act
        var (status, body, _) = await PostAsync(server, RegisterRoute, Registration(email));

        // Assert
        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal(IdentityMessages.Registered, body.GetProperty("messages")[0].GetString());
        var data = body.GetProperty("data");
        var person = Heimdall.PersonOf(email)!.Value;
        var account = await QueryDatabaseAsync(server, database => database.Accounts
            .Include(x => x.Devices).ThenInclude(x => x.Session)
            .SingleAsync(x => x.HeimdallIdentityId == person, Token));
        var device = Assert.Single(account.Devices);
        Assert.Equal(account.PublicId, data.GetProperty("accountId").GetGuid());
        Assert.Equal(device.PublicId, data.GetProperty("deviceId").GetGuid());
        Assert.Equal("Ada's laptop", device.Name);
        Assert.Equal(DevicePlatform.Linux, device.Platform);
        Assert.Equal(DeviceClient.App, device.Client);
        Assert.Equal(DeviceKind.Full, device.Kind);
        Assert.Equal(Convert.FromBase64String(s_encryptionKey), device.EncryptionPublicKey);
        Assert.Equal(Convert.FromBase64String(s_signingKey), device.SigningPublicKey);

        var renewal = data.GetProperty("renewalToken").GetString()!;
        Assert.Equal(RenewalTokens.HashOf(renewal), device.Session.RenewalTokenHash);
        Assert.Null(device.Session.EndedAt);
        Assert.Equal(device.Session.RenewalExpiresAt.ToUnixTimeSeconds(),
            data.GetProperty("renewalTokenExpiresAt").GetDateTimeOffset().ToUnixTimeSeconds());

        var accessToken = data.GetProperty("accessToken").GetString()!;
        var identity = await server.Services.GetRequiredService<AccessTokenReader>().ReadAsync(accessToken);
        Assert.Equal(new Shared.Security.DeviceSessionIdentity(account.PublicId, device.PublicId, DeviceKind.Full), identity);

        Assert.Equal(1, Heimdall.RequestsTo("/api/auth/register"));
        Assert.Equal(1, Heimdall.RequestsTo("/api/auth/login"));
        NothingSecretWasLogged(email, renewal, accessToken);
    }

    [FunctionalFact]
    public async Task GivenACodeAlreadyUsed_WhenAnotherVisitorRegisters_ThenTheInvitationCannotBeUsedAndNothingIsCreated()
    {
        // Arrange
        var server = Start();
        await PostAsync(server, RegisterRoute, Registration(NewEmail()));
        var accounts = await AccountsAsync(server);

        // Act
        var (status, body, _) = await PostAsync(server, RegisterRoute, Registration(NewEmail()));
        var (_, check, _) = await PostAsync(server, CheckRoute, new { code = FakeHeimdall.ValidCode });

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal([IdentityMessages.InvitationUnusable], Errors(body));
        Assert.Equal(accounts, await AccountsAsync(server));
        Assert.False(check.GetProperty("data").GetProperty("valid").GetBoolean());
    }

    [FunctionalFact]
    public async Task GivenMissingFields_WhenTheVisitorRegisters_ThenTheyAreNamedInMosaicsWordsAndHeimdallIsNotAsked()
    {
        // Arrange
        var server = Start();
        var registration = Registration("not-an-address", name: " ", password: "short");

        // Act
        var (status, body, _) = await PostAsync(server, RegisterRoute, registration);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal([IdentityMessages.NameRequired, IdentityMessages.EmailInvalid, IdentityMessages.PasswordTooShort],
            Errors(body));
        Assert.Empty(Heimdall.Requests);
    }

    [FunctionalFact]
    public async Task GivenHeimdallRefusingAField_WhenTheVisitorRegisters_ThenItIsNamedInMosaicsWordsNotHeimdalls()
    {
        // Arrange
        Heimdall.RegisterAnswer = () => FakeHeimdall.Errors(StatusCodes.Status400BadRequest,
            FakeHeimdall.PasswordTooShortMessage);
        var server = Start();

        // Act
        var (status, body, _) = await PostAsync(server, RegisterRoute, Registration(NewEmail()));

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal([IdentityMessages.PasswordTooShort], Errors(body));
    }

    [FunctionalFact]
    public async Task GivenAnAddressAlreadyRegistered_WhenTheVisitorRegisters_ThenTheyAreToldToSignInAndNothingIsCreated()
    {
        // Arrange
        var server = Start();
        var email = NewEmail();
        Heimdall.AddPerson(email, Password);
        var accounts = await AccountsAsync(server);

        // Act
        var (status, body, _) = await PostAsync(server, RegisterRoute, Registration(email));

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal([IdentityMessages.AlreadyRegistered], Errors(body));
        Assert.Equal(accounts, await AccountsAsync(server));
        Assert.DoesNotContain(FakeHeimdall.AlreadyRegisteredMessage, body.ToString());
    }

    [FunctionalFact]
    public async Task GivenHeimdallFailing_WhenTheVisitorRegisters_ThenRegistrationIsUnavailable503AndNothingIsCreated()
    {
        // Arrange
        Heimdall.RegisterAnswer = () => Results.StatusCode(StatusCodes.Status502BadGateway);
        var server = Start();
        var accounts = await AccountsAsync(server);

        // Act
        var (status, body, _) = await PostAsync(server, RegisterRoute, Registration(NewEmail()));

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal([IdentityMessages.RegistrationUnavailable], Errors(body));
        Assert.Equal(accounts, await AccountsAsync(server));
    }

    [FunctionalFact]
    public async Task GivenHeimdallUnreachable_WhenTheVisitorRegisters_ThenRegistrationIsUnavailable503()
    {
        // Arrange
        Env.Set("MOSAIC_HEIMDALL_BASE_URL", "http://127.0.0.1:9/");
        var server = Start();

        // Act
        var (status, body, _) = await PostAsync(server, RegisterRoute, Registration(NewEmail()));

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal([IdentityMessages.RegistrationUnavailable], Errors(body));
    }

    [FunctionalFact]
    public async Task GivenASignInTokenOfAnotherAudience_WhenTheVisitorRegisters_ThenRegistrationIsUnavailableAndNothingIsCreated()
    {
        // Arrange
        Heimdall.SignInAnswer = () => FakeHeimdall.Data(new
        {
            token = Heimdall.SignToken(FakeHeimdall.UserClaims(Guid.NewGuid()), audience: "someone-else"),
            requiresTwoFactor = false,
            processingRestricted = false
        });
        var server = Start();
        var accounts = await AccountsAsync(server);

        // Act
        var (status, body, _) = await PostAsync(server, RegisterRoute, Registration(NewEmail()));

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal([IdentityMessages.RegistrationUnavailable], Errors(body));
        Assert.Equal(accounts, await AccountsAsync(server));
    }

    [FunctionalFact]
    public async Task GivenTooManyAttemptsForOneAddress_WhenTheVisitorRegistersAgain_ThenItIs429WithAWait()
    {
        // Arrange
        var server = Start();
        var email = NewEmail();

        for (var attempt = 0; attempt < 5; attempt++)
        {
            await PostAsync(server, RegisterRoute, Registration(email, code: "WRONG-CODE"));
        }

        // Act
        var (status, body, response) = await PostAsync(server, RegisterRoute, Registration(email));

        // Assert
        Assert.Equal(HttpStatusCode.TooManyRequests, status);
        Assert.Equal([IdentityMessages.TooManyAttempts], Errors(body));
        Assert.Equal(TimeSpan.FromSeconds(300), response.Headers.RetryAfter!.Delta);
        Assert.Equal(5, Heimdall.RequestsTo("/api/auth/register"));
    }

    [FunctionalFact]
    public async Task GivenHeimdallRefusingForTooManyAttempts_WhenTheVisitorRegisters_ThenItIs429WithHeimdallsWait()
    {
        // Arrange
        Heimdall.RegisterAnswer = () => new RetryAfterResult(FakeHeimdall.Errors(StatusCodes.Status429TooManyRequests,
            "Too many requests."), 12);
        var server = Start();

        // Act
        var (status, body, response) = await PostAsync(server, RegisterRoute, Registration(NewEmail()));

        // Assert
        Assert.Equal(HttpStatusCode.TooManyRequests, status);
        Assert.Equal([IdentityMessages.TooManyAttempts], Errors(body));
        Assert.Equal(TimeSpan.FromSeconds(12), response.Headers.RetryAfter!.Delta);
    }

    [FunctionalFact]
    public async Task GivenAnIdentityThatAlreadyHasAnAccount_WhenItRegistersADevice_ThenTheDeviceJoinsThatAccount()
    {
        // Arrange
        var server = Start();
        var first = NewEmail();
        await PostAsync(server, RegisterRoute, Registration(first));
        var person = Heimdall.PersonOf(first)!.Value;
        Heimdall.RegisterAnswer = () => FakeHeimdall.Data(new { personId = person }, StatusCodes.Status201Created);
        var accounts = await AccountsAsync(server);

        // Act
        var (status, body, _) = await PostAsync(server, RegisterRoute, Registration(first));

        // Assert
        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal(accounts, await AccountsAsync(server));
        var devices = await QueryDatabaseAsync(server, database => database.Devices
            .Where(x => x.Account.HeimdallIdentityId == person).CountAsync(Token));
        Assert.Equal(2, devices);
        var accountId = await QueryDatabaseAsync(server, database => database.Accounts
            .Where(x => x.HeimdallIdentityId == person).Select(x => x.PublicId).SingleAsync(Token));
        Assert.Equal(accountId, body.GetProperty("data").GetProperty("accountId").GetGuid());
    }

    [FunctionalFact]
    public async Task GivenABodyThatIsNotJson_WhenSentToRegister_ThenTheRequiredFieldsAreNamed()
    {
        // Arrange
        var server = Start();

        // Act
        var response = await server.Client.PostAsync(RegisterRoute,
            new StringContent("not json", Encoding.UTF8, "application/json"), Token);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token)).RootElement;

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(IdentityMessages.NameRequired, Errors(body));
        Assert.Empty(Heimdall.Requests);
    }

    [FunctionalFact]
    public async Task GivenABodyOverTheLimit_WhenSentToRegister_ThenItIsRefused413()
    {
        // Arrange
        var server = Start();
        var registration = JsonSerializer.Serialize(Registration(NewEmail(), name: new string('a', 20 * 1024)));

        // Act
        var response = await server.Client.PostAsync(RegisterRoute,
            new StringContent(registration, Encoding.UTF8, "application/json"), Token);

        // Assert
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Empty(Heimdall.Requests);
    }

    private static Dictionary<string, object?> Device() => new()
    {
        ["name"] = "Ada's phone",
        ["platform"] = "Android",
        ["client"] = "App",
        ["encryptionPublicKey"] = s_encryptionKey,
        ["signingPublicKey"] = s_signingKey
    };

    private static Dictionary<string, object?> SignIn(string email, string password = Password) => new()
    {
        ["email"] = email,
        ["password"] = password,
        ["device"] = Device()
    };

    private static Dictionary<string, object?> Verification(string challenge, string? code = FakeHeimdall.TwoFactorCode,
        string? recoveryCode = null) => new()
        {
            ["challengeToken"] = challenge,
            ["code"] = code,
            ["recoveryCode"] = recoveryCode,
            ["device"] = Device()
        };

    private async Task<string> ChallengeAsync(WebApiHost<Program> server, string email)
    {
        Heimdall.AddPerson(email, Password, twoFactor: true);
        var (_, body, _) = await PostAsync(server, SignInRoute, SignIn(email));

        return body.GetProperty("data").GetProperty("challengeToken").GetString()!;
    }

    private static Task<int> DevicesOfAsync(WebApiHost<Program> server, Guid person) =>
        QueryDatabaseAsync(server, database => database.Devices
            .Where(x => x.Account.HeimdallIdentityId == person).CountAsync(Token));

    [FunctionalFact]
    public async Task GivenAnIdentityWithoutAnAccount_WhenItSignsIn_ThenTheAccountDeviceAndSessionAreCreatedAndReturned()
    {
        // Arrange
        var server = Start();
        var email = NewEmail();
        var person = Heimdall.AddPerson(email, Password);

        // Act
        var (status, body, _) = await PostAsync(server, SignInRoute, SignIn(email));

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(IdentityMessages.SignedIn, body.GetProperty("messages")[0].GetString());
        var data = body.GetProperty("data");
        Assert.False(data.GetProperty("requiresTwoFactor").GetBoolean());
        Assert.False(data.GetProperty("hasVault").GetBoolean());
        var account = await QueryDatabaseAsync(server, database => database.Accounts
            .Include(x => x.Devices).ThenInclude(x => x.Session)
            .SingleAsync(x => x.HeimdallIdentityId == person, Token));
        var device = Assert.Single(account.Devices);
        Assert.Equal(account.PublicId, data.GetProperty("accountId").GetGuid());
        Assert.Equal(device.PublicId, data.GetProperty("deviceId").GetGuid());
        Assert.Equal(DevicePlatform.Android, device.Platform);
        Assert.Equal(DeviceKind.Full, device.Kind);
        Assert.Equal(Convert.FromBase64String(s_encryptionKey), device.EncryptionPublicKey);

        var renewal = data.GetProperty("renewalToken").GetString()!;
        Assert.Equal(RenewalTokens.HashOf(renewal), device.Session.RenewalTokenHash);
        var accessToken = data.GetProperty("accessToken").GetString()!;
        var identity = await server.Services.GetRequiredService<AccessTokenReader>().ReadAsync(accessToken);
        Assert.Equal(new Shared.Security.DeviceSessionIdentity(account.PublicId, device.PublicId, DeviceKind.Full), identity);

        var sent = Assert.Single(Heimdall.Requests);
        Assert.Equal("/api/auth/login", sent.Path);
        Assert.Equal(FakeHeimdall.ScopeId.ToString(), sent.Body.GetProperty("scopeId").GetString());
        NothingSecretWasLogged(email, renewal, accessToken);
    }

    [FunctionalFact]
    public async Task GivenAnIdentityThatAlreadyHasAnAccount_WhenItSignsInAnotherDevice_ThenTheDeviceJoinsThatAccount()
    {
        // Arrange
        var server = Start();
        var email = NewEmail();
        await PostAsync(server, RegisterRoute, Registration(email));
        var person = Heimdall.PersonOf(email)!.Value;
        var accounts = await AccountsAsync(server);

        // Act
        var (status, body, _) = await PostAsync(server, SignInRoute, SignIn(email));

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(accounts, await AccountsAsync(server));
        Assert.Equal(2, await DevicesOfAsync(server, person));
        var accountId = await QueryDatabaseAsync(server, database => database.Accounts
            .Where(x => x.HeimdallIdentityId == person).Select(x => x.PublicId).SingleAsync(Token));
        Assert.Equal(accountId, body.GetProperty("data").GetProperty("accountId").GetGuid());
    }

    [FunctionalFact]
    public async Task GivenAnIdentityWithTwoFactor_WhenItSignsInAndAnswersTheChallenge_ThenTheDeviceIsSignedInOnlyAfterTheCode()
    {
        // Arrange
        var server = Start();
        var email = NewEmail();
        var person = Heimdall.AddPerson(email, Password, twoFactor: true);

        // Act
        var (challengeStatus, challengeBody, _) = await PostAsync(server, SignInRoute, SignIn(email));
        var challenge = challengeBody.GetProperty("data");
        var accountsBeforeTheCode = await AccountsAsync(server);
        var devicesBeforeTheCode = await DevicesOfAsync(server, person);
        var (status, body, _) = await PostAsync(server, VerifyRoute,
            Verification(challenge.GetProperty("challengeToken").GetString()!));

        // Assert
        Assert.Equal(HttpStatusCode.OK, challengeStatus);
        Assert.Equal(IdentityMessages.TwoFactorRequired, challengeBody.GetProperty("messages")[0].GetString());
        Assert.True(challenge.GetProperty("requiresTwoFactor").GetBoolean());
        Assert.Equal(["App", "Email"],
            challenge.GetProperty("twoFactorMethods").EnumerateArray().Select(x => x.GetString()).ToArray());
        Assert.Equal(JsonValueKind.Null, challenge.GetProperty("accessToken").ValueKind);
        Assert.Equal(0, devicesBeforeTheCode);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(IdentityMessages.SignedIn, body.GetProperty("messages")[0].GetString());
        Assert.Equal(1, await DevicesOfAsync(server, person));
        Assert.Equal(accountsBeforeTheCode + 1, await AccountsAsync(server));
        var sent = Heimdall.Requests.Single(x => x.Path == "/api/auth/2fa/verify");
        Assert.Equal(FakeHeimdall.TwoFactorCode, sent.Body.GetProperty("code").GetString());
        NothingSecretWasLogged(email, FakeHeimdall.TwoFactorCode, challenge.GetProperty("challengeToken").GetString()!,
            body.GetProperty("data").GetProperty("accessToken").GetString()!);
    }

    [FunctionalFact]
    public async Task GivenARecoveryCode_WhenTheChallengeIsAnswered_ThenTheDeviceIsSignedIn()
    {
        // Arrange
        var server = Start();
        var challenge = await ChallengeAsync(server, NewEmail());

        // Act
        var (status, body, _) = await PostAsync(server, VerifyRoute,
            Verification(challenge, code: null, recoveryCode: FakeHeimdall.RecoveryCode));

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.False(string.IsNullOrEmpty(body.GetProperty("data").GetProperty("renewalToken").GetString()));
    }

    [FunctionalFact]
    public async Task GivenAWrongCode_WhenTheChallengeIsAnswered_ThenItIs401CodeWrongAndNothingIsCreated()
    {
        // Arrange
        var server = Start();
        var challenge = await ChallengeAsync(server, NewEmail());
        var accounts = await AccountsAsync(server);

        // Act
        var (status, body, _) = await PostAsync(server, VerifyRoute, Verification(challenge, code: "000000"));

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Equal([IdentityMessages.CodeWrong], Errors(body));
        Assert.Equal(accounts, await AccountsAsync(server));
        Assert.DoesNotContain(FakeHeimdall.FactorInvalidMessage, body.ToString());
    }

    [FunctionalFact]
    public async Task GivenAnExpiredChallenge_WhenItIsAnswered_ThenItIs401AndTheVisitorSignsInAgain()
    {
        // Arrange
        var server = Start();
        var challenge = await ChallengeAsync(server, NewEmail());
        Heimdall.ExpireChallenges();

        // Act
        var (status, body, _) = await PostAsync(server, VerifyRoute, Verification(challenge));

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Equal([IdentityMessages.ChallengeExpired], Errors(body));
    }

    [FunctionalFact]
    public async Task GivenAChallenge_WhenANewEmailCodeIsAskedFor_ThenHeimdallIsAskedWithTheChallengeAndItIs200()
    {
        // Arrange
        var server = Start();
        var challenge = await ChallengeAsync(server, NewEmail());

        // Act
        var (status, body, _) = await PostAsync(server, ResendRoute, new { challengeToken = challenge });

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(IdentityMessages.CodeResent, body.GetProperty("messages")[0].GetString());
        var sent = Heimdall.Requests.Single(x => x.Path == "/api/auth/2fa/challenge/resend");
        Assert.Equal(challenge, sent.Body.GetProperty("challengeToken").GetString());
        NothingSecretWasLogged(challenge);
    }

    [FunctionalFact]
    public async Task GivenHeimdallFailing_WhenANewEmailCodeIsAskedFor_ThenItIs503()
    {
        // Arrange
        Heimdall.ResendAnswer = () => Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        var server = Start();

        // Act
        var (status, body, _) = await PostAsync(server, ResendRoute, new { challengeToken = "challenge-anything" });

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal([IdentityMessages.SignInUnavailable], Errors(body));
    }

    [FunctionalFact]
    public async Task GivenAWrongPassword_WhenSigningIn_ThenItIs401WithoutSayingWhichAndNothingIsCreated()
    {
        // Arrange
        var server = Start();
        var email = NewEmail();
        Heimdall.AddPerson(email, Password);
        var accounts = await AccountsAsync(server);

        // Act
        var (status, body, _) = await PostAsync(server, SignInRoute, SignIn(email, "not the password"));
        var (unknownStatus, unknownBody, _) = await PostAsync(server, SignInRoute, SignIn(NewEmail()));

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Equal([IdentityMessages.CredentialsWrong], Errors(body));
        Assert.Equal(HttpStatusCode.Unauthorized, unknownStatus);
        Assert.Equal([IdentityMessages.CredentialsWrong], Errors(unknownBody));
        Assert.Equal(accounts, await AccountsAsync(server));
        Assert.DoesNotContain(FakeHeimdall.InvalidCredentialsMessage, body.ToString());
        NothingSecretWasLogged(email, "not the password");
    }

    [FunctionalFact]
    public async Task GivenATokenOfAUserOfAnotherScope_WhenSigningIn_ThenItIs401CredentialsWrongAndNothingIsCreated()
    {
        // Arrange
        var claims = FakeHeimdall.UserClaims(Guid.NewGuid());
        claims["scopeId"] = Guid.NewGuid().ToString();
        Heimdall.SignInAnswer = () => FakeHeimdall.Data(new
        {
            token = Heimdall.SignToken(claims),
            requiresTwoFactor = false,
            processingRestricted = false
        });
        var server = Start();
        var accounts = await AccountsAsync(server);

        // Act
        var (status, body, _) = await PostAsync(server, SignInRoute, SignIn(NewEmail()));

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Equal([IdentityMessages.CredentialsWrong], Errors(body));
        Assert.Equal(accounts, await AccountsAsync(server));
    }

    [FunctionalFact]
    public async Task GivenAnIdentityWhoseProcessingIsRestricted_WhenSigningIn_ThenItIs503AndNothingIsCreated()
    {
        // Arrange
        Heimdall.SignInAnswer = () => FakeHeimdall.Data(new
        {
            token = Heimdall.SignToken(FakeHeimdall.UserClaims(Guid.NewGuid())),
            requiresTwoFactor = false,
            processingRestricted = true
        });
        var server = Start();
        var accounts = await AccountsAsync(server);

        // Act
        var (status, body, _) = await PostAsync(server, SignInRoute, SignIn(NewEmail()));

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal([IdentityMessages.SignInUnavailable], Errors(body));
        Assert.Equal(accounts, await AccountsAsync(server));
    }

    [FunctionalFact]
    public async Task GivenHeimdallFailing_WhenSigningIn_ThenItIs503SignInUnavailable()
    {
        // Arrange
        Heimdall.SignInAnswer = () => Results.StatusCode(StatusCodes.Status500InternalServerError);
        var server = Start();

        // Act
        var (status, body, _) = await PostAsync(server, SignInRoute, SignIn(NewEmail()));

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal([IdentityMessages.SignInUnavailable], Errors(body));
    }

    [FunctionalFact]
    public async Task GivenHeimdallFailing_WhenTheChallengeIsAnswered_ThenItIs503SignInUnavailable()
    {
        // Arrange
        Heimdall.VerifyAnswer = () => Results.StatusCode(StatusCodes.Status502BadGateway);
        var server = Start();

        // Act
        var (status, body, _) = await PostAsync(server, VerifyRoute, Verification("challenge-anything"));

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal([IdentityMessages.SignInUnavailable], Errors(body));
    }

    [FunctionalFact]
    public async Task GivenHeimdallRefusingForTooManyAttempts_WhenSigningIn_ThenItIs429WithHeimdallsWait()
    {
        // Arrange
        Heimdall.SignInAnswer = () => new RetryAfterResult(FakeHeimdall.Errors(StatusCodes.Status429TooManyRequests,
            "Too many requests."), 44);
        var server = Start();

        // Act
        var (status, body, response) = await PostAsync(server, SignInRoute, SignIn(NewEmail()));

        // Assert
        Assert.Equal(HttpStatusCode.TooManyRequests, status);
        Assert.Equal([IdentityMessages.TooManyAttempts], Errors(body));
        Assert.Equal(TimeSpan.FromSeconds(44), response.Headers.RetryAfter!.Delta);
    }

    [FunctionalFact]
    public async Task GivenHeimdallRefusingForTooManyAttempts_WhenTheChallengeIsAnswered_ThenItIs429WithHeimdallsWait()
    {
        // Arrange
        Heimdall.VerifyAnswer = () => new RetryAfterResult(FakeHeimdall.Errors(StatusCodes.Status429TooManyRequests,
            "Too many requests."), 21);
        var server = Start();

        // Act
        var (status, _, response) = await PostAsync(server, VerifyRoute, Verification("challenge-anything"));

        // Assert
        Assert.Equal(HttpStatusCode.TooManyRequests, status);
        Assert.Equal(TimeSpan.FromSeconds(21), response.Headers.RetryAfter!.Delta);
    }

    [FunctionalFact]
    public async Task GivenTooManySignInsForOneEmail_WhenItSignsInAgain_ThenItIs429WithAWaitAndHeimdallIsNotAsked()
    {
        // Arrange
        var server = Start();
        var email = NewEmail();
        Heimdall.AddPerson(email, Password);

        for (var attempt = 0; attempt < 5; attempt++)
        {
            await PostAsync(server, SignInRoute, SignIn(email, "a wrong password"));
        }

        // Act
        var (status, body, response) = await PostAsync(server, SignInRoute, SignIn(email.ToUpperInvariant()));

        // Assert
        Assert.Equal(HttpStatusCode.TooManyRequests, status);
        Assert.Equal([IdentityMessages.TooManyAttempts], Errors(body));
        Assert.Equal(TimeSpan.FromSeconds(300), response.Headers.RetryAfter!.Delta);
        Assert.Equal(5, Heimdall.RequestsTo("/api/auth/login"));
    }

    [FunctionalFact]
    public async Task GivenMissingFields_WhenSigningIn_ThenTheyAreNamedAndHeimdallIsNotAsked()
    {
        // Arrange
        var server = Start();

        // Act
        var (status, body, _) = await PostAsync(server, SignInRoute, new { email = "not-an-address" });

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal([IdentityMessages.EmailInvalid, IdentityMessages.PasswordRequired, IdentityMessages.DeviceRequired],
            Errors(body));
        Assert.Empty(Heimdall.Requests);
    }

    [FunctionalFact]
    public async Task GivenAnAnswerWithoutACode_WhenSentToVerify_ThenItIs400AndHeimdallIsNotAsked()
    {
        // Arrange
        var server = Start();

        // Act
        var (status, body, _) = await PostAsync(server, VerifyRoute, Verification("challenge-anything", code: null));

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal([IdentityMessages.CodeRequired], Errors(body));
        Assert.Empty(Heimdall.Requests);
    }

    [FunctionalFact]
    public async Task GivenABodyOverTheLimit_WhenSentToSignIn_ThenItIsRefused413()
    {
        // Arrange
        var server = Start();
        var signIn = JsonSerializer.Serialize(SignIn(new string('a', 20 * 1024)));

        // Act
        var response = await server.Client.PostAsync(SignInRoute,
            new StringContent(signIn, Encoding.UTF8, "application/json"), Token);

        // Assert
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Empty(Heimdall.Requests);
    }

    private static string NewGoogleSubject() => Guid.NewGuid().ToString("N");

    private static Dictionary<string, object?> GoogleSignIn(string idToken, string? nonce = null,
        string? invitationCode = null) => new()
        {
            ["idToken"] = idToken,
            ["nonce"] = nonce,
            ["invitationCode"] = invitationCode,
            ["device"] = Device()
        };

    [FunctionalFact]
    public async Task GivenAGoogleAccountWithAnInvitation_WhenItSignsInForTheFirstTime_ThenTheAccountDeviceAndSessionAreCreated()
    {
        // Arrange
        var server = Start();
        var subject = NewGoogleSubject();
        var email = NewEmail();
        var token = Heimdall.GoogleIdToken(subject, email, nonce: "the-apps-nonce");

        // Act
        var (status, body, _) = await PostAsync(server, GoogleRoute,
            GoogleSignIn(token, "the-apps-nonce", FakeHeimdall.ValidCode));

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(IdentityMessages.SignedIn, body.GetProperty("messages")[0].GetString());
        var data = body.GetProperty("data");
        Assert.False(data.GetProperty("hasVault").GetBoolean());
        var identity = Heimdall.GoogleUserOf(subject)!.Value;
        var account = await QueryDatabaseAsync(server, database => database.Accounts
            .Include(x => x.Devices).ThenInclude(x => x.Session)
            .SingleAsync(x => x.HeimdallIdentityId == identity, Token));
        var device = Assert.Single(account.Devices);
        Assert.Equal(account.PublicId, data.GetProperty("accountId").GetGuid());
        Assert.Equal(device.PublicId, data.GetProperty("deviceId").GetGuid());
        Assert.Equal(DeviceKind.Full, device.Kind);
        var renewal = data.GetProperty("renewalToken").GetString()!;
        Assert.Equal(RenewalTokens.HashOf(renewal), device.Session.RenewalTokenHash);
        var accessToken = data.GetProperty("accessToken").GetString()!;

        var sent = Assert.Single(Heimdall.Requests);
        Assert.Equal(GoogleRoute, sent.Path);
        Assert.Equal(FakeHeimdall.ScopeId.ToString(), sent.Body.GetProperty("scopeId").GetString());
        Assert.Equal(token, sent.Body.GetProperty("idToken").GetString());
        Assert.Equal("the-apps-nonce", sent.Body.GetProperty("nonce").GetString());
        Assert.Equal(FakeHeimdall.ValidCode, sent.Body.GetProperty("invitationCode").GetString());
        NothingSecretWasLogged(token, subject, email, "the-apps-nonce", renewal, accessToken);
    }

    [FunctionalFact]
    public async Task GivenAGoogleAccountThatAlreadyHasAnAccount_WhenItSignsInAnotherDevice_ThenTheDeviceJoinsThatAccount()
    {
        // Arrange
        var server = Start();
        var subject = NewGoogleSubject();
        var email = NewEmail();
        await PostAsync(server, GoogleRoute,
            GoogleSignIn(Heimdall.GoogleIdToken(subject, email), invitationCode: FakeHeimdall.ValidCode));
        var identity = Heimdall.GoogleUserOf(subject)!.Value;
        var accounts = await AccountsAsync(server);

        // Act
        var (status, body, _) = await PostAsync(server, GoogleRoute, GoogleSignIn(Heimdall.GoogleIdToken(subject, email)));

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(accounts, await AccountsAsync(server));
        Assert.Equal(2, await DevicesOfAsync(server, identity));
        var accountId = await QueryDatabaseAsync(server, database => database.Accounts
            .Where(x => x.HeimdallIdentityId == identity).Select(x => x.PublicId).SingleAsync(Token));
        Assert.Equal(accountId, body.GetProperty("data").GetProperty("accountId").GetGuid());
    }

    [FunctionalFact]
    public async Task GivenANewGoogleAccountWithoutAnInvitation_WhenItSignsIn_ThenItIs403InviteOnlyAndNothingIsCreated()
    {
        // Arrange
        var server = Start();
        var accounts = await AccountsAsync(server);

        // Act
        var (status, body, _) = await PostAsync(server, GoogleRoute,
            GoogleSignIn(Heimdall.GoogleIdToken(NewGoogleSubject(), NewEmail())));
        var (badCodeStatus, badCodeBody, _) = await PostAsync(server, GoogleRoute,
            GoogleSignIn(Heimdall.GoogleIdToken(NewGoogleSubject(), NewEmail()), invitationCode: "WRONG-CODE"));

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal([IdentityMessages.InviteOnly], Errors(body));
        Assert.Equal(HttpStatusCode.Forbidden, badCodeStatus);
        Assert.Equal([IdentityMessages.InviteOnly], Errors(badCodeBody));
        Assert.Equal(accounts, await AccountsAsync(server));
        Assert.DoesNotContain(FakeHeimdall.InvitationOnlyMessage, body.ToString());
    }

    [FunctionalFact]
    public async Task GivenAGoogleTokenAlreadyUsedOrForAnotherNonce_WhenSignedIn_ThenItIs401AndTheAppTriesAgain()
    {
        // Arrange
        var server = Start();
        var subject = NewGoogleSubject();
        var email = NewEmail();
        Heimdall.AddGoogleUser(subject);
        var used = Heimdall.GoogleIdToken(subject, email);
        await PostAsync(server, GoogleRoute, GoogleSignIn(used));

        // Act
        var (usedStatus, usedBody, _) = await PostAsync(server, GoogleRoute, GoogleSignIn(used));
        var (nonceStatus, nonceBody, _) = await PostAsync(server, GoogleRoute,
            GoogleSignIn(Heimdall.GoogleIdToken(subject, email, nonce: "Google's"), nonce: "the app's"));

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, usedStatus);
        Assert.Equal([IdentityMessages.GoogleSignInFailed], Errors(usedBody));
        Assert.Equal(HttpStatusCode.Unauthorized, nonceStatus);
        Assert.Equal([IdentityMessages.GoogleSignInFailed], Errors(nonceBody));
    }

    [FunctionalFact]
    public async Task GivenATokenThatIsNotAGoogleIdToken_WhenSignedIn_ThenItIs401AndHeimdallIsNotAsked()
    {
        // Arrange
        var server = Start();

        // Act
        var (status, body, _) = await PostAsync(server, GoogleRoute, GoogleSignIn("not-a-google-token"));

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Equal([IdentityMessages.GoogleSignInFailed], Errors(body));
        Assert.Empty(Heimdall.Requests);
    }

    [FunctionalFact]
    public async Task GivenTheEmailOfAPasswordIdentity_WhenANewGoogleAccountSignsIn_ThenItIs409SignInWithThePassword()
    {
        // Arrange
        var server = Start();
        var email = NewEmail();
        Heimdall.AddPerson(email, Password);

        // Act
        var (status, body, _) = await PostAsync(server, GoogleRoute,
            GoogleSignIn(Heimdall.GoogleIdToken(NewGoogleSubject(), email), invitationCode: FakeHeimdall.ValidCode));

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal([IdentityMessages.GoogleEmailHasPassword], Errors(body));
    }

    [FunctionalFact]
    public async Task GivenAGoogleAccountWhoseEmailGoogleHasNotVerified_WhenItSignsUp_ThenItIs403VerifyItFirst()
    {
        // Arrange
        var server = Start();

        // Act
        var (status, body, _) = await PostAsync(server, GoogleRoute, GoogleSignIn(
            Heimdall.GoogleIdToken(NewGoogleSubject(), NewEmail(), emailVerified: false),
            invitationCode: FakeHeimdall.ValidCode));

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal([IdentityMessages.GoogleEmailUnverified], Errors(body));
    }

    [FunctionalFact]
    public async Task GivenGoogleSignInTurnedOffForMosaicsScope_WhenSignedIn_ThenItIs503SignInUnavailable()
    {
        // Arrange
        Heimdall.GoogleSignInEnabled = false;
        var server = Start();

        // Act
        var (status, body, _) = await PostAsync(server, GoogleRoute,
            GoogleSignIn(Heimdall.GoogleIdToken(NewGoogleSubject(), NewEmail())));

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal([IdentityMessages.SignInUnavailable], Errors(body));
    }

    [FunctionalFact]
    public async Task GivenHeimdallFailing_WhenSignedInWithGoogle_ThenItIs503SignInUnavailable()
    {
        // Arrange
        Heimdall.GoogleAnswer = () => Results.StatusCode(StatusCodes.Status500InternalServerError);
        var server = Start();

        // Act
        var (status, body, _) = await PostAsync(server, GoogleRoute,
            GoogleSignIn(Heimdall.GoogleIdToken(NewGoogleSubject(), NewEmail())));

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal([IdentityMessages.SignInUnavailable], Errors(body));
    }

    [FunctionalFact]
    public async Task GivenTooManyAttemptsForOneGoogleAccount_WhenItSignsInAgain_ThenItIs429WithAWait()
    {
        // Arrange
        var server = Start();
        var subject = NewGoogleSubject();
        var email = NewEmail();

        for (var attempt = 0; attempt < 5; attempt++)
        {
            await PostAsync(server, GoogleRoute, GoogleSignIn(Heimdall.GoogleIdToken(subject, email)));
        }

        // Act
        var (status, body, response) = await PostAsync(server, GoogleRoute,
            GoogleSignIn(Heimdall.GoogleIdToken(subject, email), invitationCode: FakeHeimdall.ValidCode));

        // Assert
        Assert.Equal(HttpStatusCode.TooManyRequests, status);
        Assert.Equal([IdentityMessages.TooManyAttempts], Errors(body));
        Assert.Equal(TimeSpan.FromSeconds(300), response.Headers.RetryAfter!.Delta);
        Assert.Equal(5, Heimdall.RequestsTo(GoogleRoute));
    }

    [FunctionalFact]
    public async Task GivenHeimdallRefusingForTooManyAttempts_WhenSignedInWithGoogle_ThenItIs429WithHeimdallsWait()
    {
        // Arrange
        Heimdall.GoogleAnswer = () => new RetryAfterResult(
            FakeHeimdall.Errors(StatusCodes.Status429TooManyRequests, "Too many requests."), 17);
        var server = Start();

        // Act
        var (status, _, response) = await PostAsync(server, GoogleRoute,
            GoogleSignIn(Heimdall.GoogleIdToken(NewGoogleSubject(), NewEmail())));

        // Assert
        Assert.Equal(HttpStatusCode.TooManyRequests, status);
        Assert.Equal(TimeSpan.FromSeconds(17), response.Headers.RetryAfter!.Delta);
    }

    private const string RecoveryRoute = "/api/auth/password-recovery";
    private const string ResetRoute = "/api/auth/password-reset";
    private const string NewPassword = "a brand new password";

    private static Dictionary<string, object?> Reset(string? token, string? newPassword = NewPassword) => new()
    {
        ["token"] = token,
        ["newPassword"] = newPassword
    };

    /// <summary>Asks for a reset of <paramref name="email" />'s password, and reads the token its email's link carries.</summary>
    private async Task<string> MailedResetTokenAsync(WebApiHost<Program> server, string email)
    {
        var (status, _, _) = await PostAsync(server, RecoveryRoute, new { email });
        Assert.Equal(HttpStatusCode.OK, status);

        return Heimdall.MailedResetToken(email) ?? throw new InvalidOperationException("No reset link was mailed.");
    }

    /// <summary>An answer's body as sent, but for the time it was made at.</summary>
    private static async Task<string> WithoutTimestampAsync(HttpResponseMessage response)
    {
        var body = System.Text.Json.Nodes.JsonNode.Parse(await response.Content.ReadAsStringAsync(Token))!.AsObject();
        Assert.True(body.Remove("timestamp"));

        return body.ToJsonString();
    }

    [FunctionalFact]
    public async Task GivenARegisteredEmail_WhenAResetIsAskedFor_ThenItIs200AndHeimdallMailsALinkForMosaicsScope()
    {
        // Arrange
        var server = Start();
        var email = NewEmail();
        Heimdall.AddPerson(email, Password);
        var accounts = await AccountsAsync(server);

        // Act
        var (status, body, _) = await PostAsync(server, RecoveryRoute, new { email = $" {email} " });

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(IdentityMessages.PasswordResetRequested, body.GetProperty("messages")[0].GetString());
        Assert.Empty(Errors(body));
        var sent = Heimdall.Requests.Single(x => x.Path == RecoveryRoute);
        Assert.Equal(email, sent.Body.GetProperty("email").GetString());
        Assert.Equal(FakeHeimdall.ScopeId.ToString(), sent.Body.GetProperty("scopeId").GetString());
        Assert.Equal(2, sent.Body.EnumerateObject().Count());
        Assert.NotNull(Heimdall.MailedResetToken(email));
        Assert.Equal(accounts, await AccountsAsync(server));
        NothingSecretWasLogged(email);
    }

    [FunctionalFact]
    public async Task GivenAnEmailNoOneRegistered_WhenAResetIsAskedFor_ThenTheAnswerIsTheSameAsForARegisteredOne()
    {
        // Arrange
        var server = Start();
        var registered = NewEmail();
        var unknown = NewEmail();
        Heimdall.AddPerson(registered, Password);

        // Act
        var forRegistered = await server.Client.PostAsJsonAsync(RecoveryRoute, new { email = registered }, Token);
        var forUnknown = await server.Client.PostAsJsonAsync(RecoveryRoute, new { email = unknown }, Token);

        // Assert
        Assert.Equal(forRegistered.StatusCode, forUnknown.StatusCode);
        Assert.Equal(await WithoutTimestampAsync(forRegistered), await WithoutTimestampAsync(forUnknown));
        Assert.Equal(forRegistered.Content.Headers.ContentType, forUnknown.Content.Headers.ContentType);
        Assert.False(forUnknown.Headers.Contains("Retry-After"));
        Assert.NotNull(Heimdall.MailedResetToken(registered));
        Assert.Null(Heimdall.MailedResetToken(unknown));
        NothingSecretWasLogged(registered, unknown);
    }

    [FunctionalFact]
    public async Task GivenTheMailedToken_WhenANewPasswordIsSet_ThenItIs200SayingThePassphraseDidNotChangeAndItSignsIn()
    {
        // Arrange
        var server = Start();
        var email = NewEmail();
        Heimdall.AddPerson(email, Password);
        var token = await MailedResetTokenAsync(server, email);

        // Act
        var (status, body, _) = await PostAsync(server, ResetRoute, Reset(token));

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(IdentityMessages.PasswordChanged, body.GetProperty("messages")[0].GetString());
        Assert.Contains("passphrase", IdentityMessages.PasswordChanged);
        var sent = Heimdall.Requests.Single(x => x.Path == ResetRoute);
        Assert.Equal(token, sent.Body.GetProperty("token").GetString());
        Assert.Equal(NewPassword, sent.Body.GetProperty("newPassword").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(server, SignInRoute, SignIn(email))).Status);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(server, SignInRoute, SignIn(email, NewPassword))).Status);
        NothingSecretWasLogged(email, token, NewPassword);
    }

    [FunctionalFact]
    public async Task GivenATokenAlreadyUsed_WhenSentAgain_ThenItIs400TheLinkNoLongerWorks()
    {
        // Arrange
        var server = Start();
        var email = NewEmail();
        Heimdall.AddPerson(email, Password);
        var token = await MailedResetTokenAsync(server, email);
        await PostAsync(server, ResetRoute, Reset(token));

        // Act
        var (status, body, _) = await PostAsync(server, ResetRoute, Reset(token, "yet another password"));

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal([IdentityMessages.ResetLinkUnusable], Errors(body));
    }

    [FunctionalFact]
    public async Task GivenAnExpiredOrUnknownToken_WhenANewPasswordIsSent_ThenItIs400TheLinkNoLongerWorks()
    {
        // Arrange
        var server = Start();
        var email = NewEmail();
        Heimdall.AddPerson(email, Password);
        var token = await MailedResetTokenAsync(server, email);
        Heimdall.ExpireResetTokens();

        // Act
        var expired = await PostAsync(server, ResetRoute, Reset(token));
        var unknown = await PostAsync(server, ResetRoute, Reset("a-token-heimdall-never-issued"));

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, expired.Status);
        Assert.Equal([IdentityMessages.ResetLinkUnusable], Errors(expired.Body));
        Assert.Equal(HttpStatusCode.BadRequest, unknown.Status);
        Assert.Equal([IdentityMessages.ResetLinkUnusable], Errors(unknown.Body));
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(server, SignInRoute, SignIn(email, NewPassword))).Status);
    }

    [FunctionalFact]
    public async Task GivenANewPasswordTooShort_WhenSent_ThenItIs400SayingWhyAndHeimdallIsNotAsked()
    {
        // Arrange
        var server = Start();

        // Act
        var (status, body, _) = await PostAsync(server, ResetRoute, Reset("a-token", "short"));

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal([IdentityMessages.PasswordTooShort], Errors(body));
        Assert.Empty(Heimdall.Requests);
    }

    [FunctionalFact]
    public async Task GivenAMalformedEmail_WhenAResetIsAskedFor_ThenItIs400NamingItAndHeimdallIsNotAsked()
    {
        // Arrange
        var server = Start();

        // Act
        var (status, body, _) = await PostAsync(server, RecoveryRoute, new { email = "not-an-address" });

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal([IdentityMessages.EmailInvalid], Errors(body));
        Assert.Empty(Heimdall.Requests);
    }

    [FunctionalFact]
    public async Task GivenHeimdallFailing_WhenAResetIsAskedForOrANewPasswordIsSent_ThenBothAre503()
    {
        // Arrange
        Heimdall.RecoveryAnswer = () => Results.StatusCode(StatusCodes.Status500InternalServerError);
        Heimdall.ResetAnswer = () => Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        var server = Start();

        // Act
        var recovery = await PostAsync(server, RecoveryRoute, new { email = NewEmail() });
        var reset = await PostAsync(server, ResetRoute, Reset("a-token"));

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, recovery.Status);
        Assert.Equal([IdentityMessages.PasswordResetUnavailable], Errors(recovery.Body));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, reset.Status);
        Assert.Equal([IdentityMessages.PasswordResetUnavailable], Errors(reset.Body));
    }

    [FunctionalFact]
    public async Task GivenTooManyResetRequestsForOneEmail_WhenAskedAgain_ThenItIs429WithAWaitAndHeimdallIsNotAsked()
    {
        // Arrange
        var server = Start();
        var email = NewEmail();

        for (var attempt = 0; attempt < 5; attempt++)
        {
            await PostAsync(server, RecoveryRoute, new { email });
        }

        // Act
        var (status, body, response) = await PostAsync(server, RecoveryRoute, new { email = email.ToUpperInvariant() });

        // Assert
        Assert.Equal(HttpStatusCode.TooManyRequests, status);
        Assert.Equal([IdentityMessages.TooManyAttempts], Errors(body));
        Assert.Equal(TimeSpan.FromSeconds(300), response.Headers.RetryAfter!.Delta);
        Assert.Equal(5, Heimdall.RequestsTo(RecoveryRoute));
    }

    [FunctionalFact]
    public async Task GivenHeimdallRefusingForTooManyAttempts_WhenANewPasswordIsSent_ThenItIs429WithHeimdallsWait()
    {
        // Arrange
        Heimdall.ResetAnswer = () => new RetryAfterResult(
            FakeHeimdall.Errors(StatusCodes.Status429TooManyRequests, "Too many requests."), 23);
        var server = Start();

        // Act
        var (status, body, response) = await PostAsync(server, ResetRoute, Reset("a-token"));

        // Assert
        Assert.Equal(HttpStatusCode.TooManyRequests, status);
        Assert.Equal([IdentityMessages.TooManyAttempts], Errors(body));
        Assert.Equal(TimeSpan.FromSeconds(23), response.Headers.RetryAfter!.Delta);
    }

    /// <summary>An answer with a <c>Retry-After</c> header, as Heimdall's 429s carry.</summary>
    private sealed class RetryAfterResult(IResult inner, int seconds) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);

            return inner.ExecuteAsync(httpContext);
        }
    }
}
