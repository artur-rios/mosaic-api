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
///     UC-01, end to end on the server: the app's side is played by the tests' requests, Heimdall's by
///     <see cref="FakeHeimdall" />, and the account, the device and its session land in the real database.
/// </summary>
public class AuthControllerTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private const string CheckRoute = "/api/auth/invitations/check";
    private const string RegisterRoute = "/api/auth/register";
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
