using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ArturRios.Mosaic.Data.Configuration;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Security;
using ArturRios.Mosaic.WebApi.Tests.Support;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Functional;
using ArturRios.Util.Test.Logging;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ArturRios.Mosaic.WebApi.Tests.Controllers;

/// <summary>
///     UC-07, end to end on the server: an identity signs in through Heimdall, which gives its account the name and email
///     Heimdall holds, and the device reads the account through <c>GET /api/accounts/me</c> (FR-AC-14). An account reads
///     only itself, an agent device nothing, and neither the name nor the email reaches a log.
/// </summary>
public class AccountsControllerTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private const string AccountRoute = "/api/accounts/me";
    private const string SignInRoute = "/api/auth/login";
    private const string RegisterRoute = "/api/auth/register";
    private const string GoogleRoute = "/api/auth/google";
    private const string SignOutRoute = "/api/sessions/current";
    private const string Password = "correct horse battery staple";

    private static readonly string s_key = Convert.ToBase64String(Enumerable.Repeat((byte)5, 32).ToArray());

    private readonly RecordingLoggerProvider _logs = new();

    private FakeHeimdall Heimdall => Fixture.Heimdall;

    private WebApiHost<Program> Start() => StartServer(options => options.LoggerProviders.Add(_logs));

    private static string NewEmail() => $"ada.{Guid.NewGuid():N}@example.com";

    private static Dictionary<string, object?> Device() => new()
    {
        ["name"] = "Ada's laptop",
        ["platform"] = "Linux",
        ["client"] = "App",
        ["encryptionPublicKey"] = s_key,
        ["signingPublicKey"] = s_key
    };

    private static async Task<JsonElement> PostAsync(WebApiHost<Program> server, string route, object body)
    {
        var response = await server.Client.PostAsJsonAsync(route, body, Token);
        var text = await response.Content.ReadAsStringAsync(Token);
        Assert.True(response.IsSuccessStatusCode, $"{route} answered {(int)response.StatusCode}");

        return JsonDocument.Parse(text).RootElement.GetProperty("data");
    }

    private static async Task<string> SignInAsync(WebApiHost<Program> server, string email) =>
        (await PostAsync(server, SignInRoute, new Dictionary<string, object?>
        {
            ["email"] = email,
            ["password"] = Password,
            ["device"] = Device()
        })).GetProperty("accessToken").GetString()!;

    private static async Task<(HttpStatusCode Status, JsonElement Body, HttpResponseMessage Response)> ReadAccountAsync(
        WebApiHost<Program> server, string? accessToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, AccountRoute);

        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        var response = await server.Client.SendAsync(request, Token);
        var text = await response.Content.ReadAsStringAsync(Token);

        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement, response);
    }

    private void NothingPersonalWasLogged(params string[] values)
    {
        foreach (var entry in _logs.Entries)
        {
            foreach (var value in values)
            {
                Assert.DoesNotContain(value, entry.ToString());
            }
        }
    }

    [FunctionalFact]
    public async Task GivenASignedInDevice_WhenItReadsTheAccount_ThenItGetsTheNameAndEmailHeimdallHoldsAndTheAccountsDetails()
    {
        // Arrange
        var server = Start();
        var email = NewEmail();
        Heimdall.AddPerson(email, Password, name: "Ada Lovelace");
        var accessToken = await SignInAsync(server, email);
        var before = DateTimeOffset.UtcNow;

        // Act
        var (status, body, response) = await ReadAccountAsync(server, accessToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(AccountMessages.AccountRead, body.GetProperty("messages")[0].GetString());
        var data = body.GetProperty("data");
        Assert.Equal("Ada Lovelace", data.GetProperty("name").GetString());
        Assert.Equal(email, data.GetProperty("email").GetString());
        Assert.InRange(data.GetProperty("createdAt").GetDateTimeOffset(), before.AddMinutes(-1), before);
        Assert.Equal(JsonValueKind.Null, data.GetProperty("plan").ValueKind);
        Assert.Equal(0, data.GetProperty("storage").GetProperty("storedBytes").GetInt64());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("storage").GetProperty("quotaBytes").ValueKind);
        Assert.Equal(JsonValueKind.Null, data.GetProperty("storage").GetProperty("itemBytes").ValueKind);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
        var read = Assert.Single(Heimdall.ProfileReads);
        Assert.Equal("/api/persons", read.Path);
        NothingPersonalWasLogged("Ada Lovelace", email);
    }

    [FunctionalFact]
    public async Task GivenARegistration_WhenTheNewDeviceReadsTheAccount_ThenItHasTheNameAndEmailRegistered()
    {
        // Arrange
        var server = Start();
        var email = NewEmail();
        var session = await PostAsync(server, RegisterRoute, new Dictionary<string, object?>
        {
            ["invitationCode"] = FakeHeimdall.ValidCode,
            ["name"] = "Ada King",
            ["email"] = email,
            ["password"] = Password,
            ["device"] = Device()
        });

        // Act
        var (status, body, _) = await ReadAccountAsync(server, session.GetProperty("accessToken").GetString());

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Ada King", body.GetProperty("data").GetProperty("name").GetString());
        Assert.Equal(email, body.GetProperty("data").GetProperty("email").GetString());
    }

    [FunctionalFact]
    public async Task GivenAGoogleSignIn_WhenTheDeviceReadsTheAccount_ThenItHasTheGoogleUsersNameAndEmail()
    {
        // Arrange
        var server = Start();
        var email = NewEmail();
        var subject = $"google-{Guid.NewGuid():N}";
        var token = Heimdall.GoogleIdToken(subject, email, nonce: "nonce", name: "Grace Hopper");
        var session = await PostAsync(server, GoogleRoute, new Dictionary<string, object?>
        {
            ["idToken"] = token,
            ["nonce"] = "nonce",
            ["invitationCode"] = FakeHeimdall.ValidCode,
            ["device"] = Device()
        });

        // Act
        var (status, body, _) = await ReadAccountAsync(server, session.GetProperty("accessToken").GetString());

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Grace Hopper", body.GetProperty("data").GetProperty("name").GetString());
        Assert.Equal(email, body.GetProperty("data").GetProperty("email").GetString());
        Assert.Equal("/api/google-users", Assert.Single(Heimdall.ProfileReads).Path);
    }

    [FunctionalFact]
    public async Task GivenANameChangedInHeimdall_WhenTheIdentitySignsInAgain_ThenTheAccountShowsTheNewOne()
    {
        // Arrange
        var server = Start();
        var email = NewEmail();
        var person = Heimdall.AddPerson(email, Password, name: "Ada Byron");
        await SignInAsync(server, email);
        Heimdall.ChangeProfile(person, "Ada Lovelace", email);

        // Act
        var (_, body, _) = await ReadAccountAsync(server, await SignInAsync(server, email));

        // Assert
        Assert.Equal("Ada Lovelace", body.GetProperty("data").GetProperty("name").GetString());
    }

    [FunctionalFact]
    public async Task GivenHeimdallCannotGiveTheRecord_WhenTheIdentitySignsInAgain_ThenItIsSignedInAndTheAccountKeepsItsNameAndEmail()
    {
        // Arrange
        var server = Start();
        var email = NewEmail();
        Heimdall.AddPerson(email, Password, name: "Ada Lovelace");
        await SignInAsync(server, email);
        Heimdall.ProfileAnswer = () => Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        // Act
        var accessToken = await SignInAsync(server, email);
        var (status, body, _) = await ReadAccountAsync(server, accessToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Ada Lovelace", body.GetProperty("data").GetProperty("name").GetString());
        Assert.Equal(email, body.GetProperty("data").GetProperty("email").GetString());
        NothingPersonalWasLogged("Ada Lovelace", email);
    }

    [FunctionalFact]
    public async Task GivenHeimdallCannotGiveTheRecordAtTheFirstSignIn_WhenTheAccountIsRead_ThenItHasNoNameOrEmailYet()
    {
        // Arrange
        var server = Start();
        var email = NewEmail();
        Heimdall.AddPerson(email, Password);
        Heimdall.ProfileAnswer = () => FakeHeimdall.Errors(StatusCodes.Status403Forbidden,
            FakeHeimdall.NotAuthorizedToViewPersonMessage);

        // Act
        var (status, body, _) = await ReadAccountAsync(server, await SignInAsync(server, email));

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("data").GetProperty("name").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("data").GetProperty("email").ValueKind);
    }

    [FunctionalFact]
    public async Task GivenTwoAccounts_WhenEachDeviceReadsTheAccount_ThenEachGetsOnlyItsOwn()
    {
        // Arrange
        var server = Start();
        var ada = NewEmail();
        var grace = NewEmail();
        Heimdall.AddPerson(ada, Password, name: "Ada Lovelace");
        Heimdall.AddPerson(grace, Password, name: "Grace Hopper");

        // Act
        var (_, adas, _) = await ReadAccountAsync(server, await SignInAsync(server, ada));
        var (_, graces, _) = await ReadAccountAsync(server, await SignInAsync(server, grace));

        // Assert
        Assert.Equal(ada, adas.GetProperty("data").GetProperty("email").GetString());
        Assert.Equal(grace, graces.GetProperty("data").GetProperty("email").GetString());
        Assert.DoesNotContain("Grace", adas.ToString());
        Assert.DoesNotContain("Ada", graces.ToString());
    }

    [FunctionalFact]
    public async Task GivenAnAgentDevice_WhenItReadsTheAccount_ThenItIsRefusedWithoutAnyDetail()
    {
        // Arrange
        var server = Start();
        var email = NewEmail();
        Heimdall.AddPerson(email, Password, name: "Ada Lovelace");
        await SignInAsync(server, email);
        string agentToken;

        await using (var scope = server.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var device = await database.Devices.Include(x => x.Account)
                .SingleAsync(x => x.Account.Email == email, Token);
            device.Kind = DeviceKind.Agent;
            await database.SaveChangesAsync(Token);
            agentToken = scope.ServiceProvider.GetRequiredService<IAccessTokenIssuer>()
                .Issue(new DeviceSessionIdentity(device.Account.PublicId, device.PublicId, DeviceKind.Agent)).Token;
        }

        // Act
        var (status, body, _) = await ReadAccountAsync(server, agentToken);

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal(AccountMessages.AgentDeviceRefused, body.GetProperty("errors")[0].GetString());
        Assert.DoesNotContain(email, body.ToString());
        Assert.DoesNotContain("Ada Lovelace", body.ToString());
    }

    [FunctionalFact]
    public async Task GivenNoAccessToken_WhenTheAccountIsRead_ThenItIsUnauthorized()
    {
        // Arrange
        var server = Start();

        // Act
        var (status, _, _) = await ReadAccountAsync(server, null);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, status);
    }

    [FunctionalFact]
    public async Task GivenADeviceThatSignedOut_WhenItReadsTheAccountWithItsOldToken_ThenItIsUnauthorized()
    {
        // Arrange
        var server = Start();
        var email = NewEmail();
        Heimdall.AddPerson(email, Password);
        var accessToken = await SignInAsync(server, email);
        using var signOut = new HttpRequestMessage(HttpMethod.Delete, SignOutRoute);
        signOut.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        Assert.Equal(HttpStatusCode.OK, (await server.Client.SendAsync(signOut, Token)).StatusCode);

        // Act
        var (status, body, _) = await ReadAccountAsync(server, accessToken);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.DoesNotContain(email, body.ToString());
    }

    [FunctionalFact]
    public async Task GivenASelfHostedServerWithAQuota_WhenTheAccountIsRead_ThenItHasNoPlanAndTheConfiguredQuota()
    {
        // Arrange
        Env.Set("MOSAIC_QUOTA_ACCOUNT_BYTES", "5368709120");
        var server = Start();
        var device = await SignInDeviceAsync(server);

        // Act
        var (status, body, _) = await ReadAccountAsync(server, device.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        var data = body.GetProperty("data");
        Assert.Equal(JsonValueKind.Null, data.GetProperty("plan").ValueKind);
        Assert.Equal(5_368_709_120, data.GetProperty("storage").GetProperty("quotaBytes").GetInt64());
    }

    [FunctionalFact]
    public async Task GivenASelfHostedServerWithAnItemLimit_WhenTheAccountIsRead_ThenItHasTheItemLimitUploadsAreHeldTo()
    {
        // Arrange
        Env.Set("MOSAIC_QUOTA_ACCOUNT_BYTES", "5368709120");
        Env.Set("MOSAIC_QUOTA_ITEM_BYTES", "2097152");
        var server = Start();
        var device = await SignInDeviceAsync(server);

        // Act
        var (status, body, _) = await ReadAccountAsync(server, device.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        var storage = body.GetProperty("data").GetProperty("storage");
        Assert.Equal(
            ["storedBytes", "quotaBytes", "itemBytes"],
            [.. storage.EnumerateObject().Select(x => x.Name)]);
        Assert.Equal(0, storage.GetProperty("storedBytes").GetInt64());
        Assert.Equal(5_368_709_120, storage.GetProperty("quotaBytes").GetInt64());
        Assert.Equal(2_097_152, storage.GetProperty("itemBytes").GetInt64());
    }

    [FunctionalFact]
    public async Task GivenTheHostedServerWithPayments_WhenAnAccountWithoutASubscriptionIsRead_ThenItsPlanSectionSaysNoPlan()
    {
        // Arrange
        foreach (var (name, value) in FunctionalFixture.PaymentsOn())
        {
            Env.Set(name, value);
        }

        Env.Set("MOSAIC_QUOTA_ACCOUNT_BYTES", "1024");
        Env.Set("MOSAIC_QUOTA_ITEM_BYTES", "512");
        var server = Start();
        var device = await SignInDeviceAsync(server);

        // Act
        var (status, body, _) = await ReadAccountAsync(server, device.Access.Token);

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        var plan = body.GetProperty("data").GetProperty("plan");
        Assert.Equal(JsonValueKind.Null, plan.GetProperty("plan").ValueKind);
        Assert.Equal(JsonValueKind.Null, plan.GetProperty("renewsAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("data").GetProperty("storage").GetProperty("quotaBytes").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("data").GetProperty("storage").GetProperty("itemBytes").ValueKind);
    }
}
