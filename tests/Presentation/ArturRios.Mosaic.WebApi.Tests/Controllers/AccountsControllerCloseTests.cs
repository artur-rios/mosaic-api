using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ArturRios.Billing.Moneta.Registration;
using ArturRios.Mosaic.Data.Configuration;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Security;
using ArturRios.Mosaic.WebApi.Controllers;
using ArturRios.Mosaic.WebApi.Hubs;
using ArturRios.Mosaic.WebApi.Tests.Data;
using ArturRios.Mosaic.WebApi.Tests.Support;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Functional;
using ArturRios.Util.Test.Logging;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ArturRios.Mosaic.WebApi.Tests.Controllers;

/// <summary>
///     UC-08, end to end on the server: a device re-authenticates through the fake Heimdall and closes its account with
///     <c>DELETE /api/accounts/me</c> (FR-AC-15). Every record of the account goes at once, its other devices are refused
///     on their next request and told over their live connections, and nothing of another account is touched. A
///     re-authentication that fails, Heimdall unavailable and a subscription that cannot be cancelled delete nothing.
///     The subscription's cancellation is played by <see cref="Canceller" />.
/// </summary>
public class AccountsControllerCloseTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private const string AccountRoute = "/api/accounts/me";
    private const string SignInRoute = "/api/auth/login";
    private const string GoogleRoute = "/api/auth/google";
    private const string RenewRoute = "/api/sessions/renew";
    private const string Password = "correct horse battery staple";

    private static readonly string s_key = Convert.ToBase64String(Enumerable.Repeat((byte)5, 32).ToArray());

    private readonly RecordingLoggerProvider _logs = new();
    private readonly Canceller _canceller = new();

    private FakeHeimdall Heimdall => Fixture.Heimdall;

    private WebApiHost<Program> Start() => StartServer(options =>
    {
        options.LoggerProviders.Add(_logs);
        options.ConfigureServices = services =>
        {
            services.RemoveAll<ISubscriptionCanceller>();
            services.AddSingleton<ISubscriptionCanceller>(_canceller);
        };
    });

    private static string NewEmail() => $"ada.{Guid.NewGuid():N}@example.com";

    private static Dictionary<string, object?> Device() => new()
    {
        ["name"] = "Ada's laptop",
        ["platform"] = "Linux",
        ["client"] = "App",
        ["encryptionPublicKey"] = s_key,
        ["signingPublicKey"] = s_key
    };

    /// <summary>A device signed in through the server, its tokens and its account's identifier.</summary>
    private sealed record Session(string AccessToken, string RenewalToken, Guid AccountId);

    private static async Task<Session> PostSessionAsync(WebApiHost<Program> server, string route, object body)
    {
        var response = await server.Client.PostAsJsonAsync(route, body, Token);
        var text = await response.Content.ReadAsStringAsync(Token);
        Assert.True(response.IsSuccessStatusCode, $"{route} answered {(int)response.StatusCode}");
        var data = JsonDocument.Parse(text).RootElement.GetProperty("data");

        return new Session(data.GetProperty("accessToken").GetString()!, data.GetProperty("renewalToken").GetString()!,
            data.GetProperty("accountId").GetGuid());
    }

    private static Task<Session> SignInAsync(WebApiHost<Program> server, string email) =>
        PostSessionAsync(server, SignInRoute, new Dictionary<string, object?>
        {
            ["email"] = email,
            ["password"] = Password,
            ["device"] = Device()
        });

    /// <summary>Signs a device in with the password and the code of an identity with two-factor authentication.</summary>
    private static async Task<Session> SignInWithCodeAsync(WebApiHost<Program> server, string email)
    {
        var challenge = await server.Client.PostAsJsonAsync(SignInRoute,
            new Dictionary<string, object?> { ["email"] = email, ["password"] = Password, ["device"] = Device() }, Token);
        var challengeToken = JsonDocument.Parse(await challenge.Content.ReadAsStringAsync(Token)).RootElement
            .GetProperty("data").GetProperty("challengeToken").GetString();

        return await PostSessionAsync(server, "/api/auth/2fa/verify", new Dictionary<string, object?>
        {
            ["challengeToken"] = challengeToken,
            ["code"] = FakeHeimdall.TwoFactorCode,
            ["device"] = Device()
        });
    }

    private Task<Session> SignInWithGoogleAsync(WebApiHost<Program> server, string subject, string email) =>
        PostSessionAsync(server, GoogleRoute, new Dictionary<string, object?>
        {
            ["idToken"] = Heimdall.GoogleIdToken(subject, email, nonce: "sign-in-nonce"),
            ["nonce"] = "sign-in-nonce",
            ["invitationCode"] = FakeHeimdall.ValidCode,
            ["device"] = Device()
        });

    private static async Task<(HttpStatusCode Status, JsonElement Body, HttpResponseMessage Response)> CloseAsync(
        WebApiHost<Program> server, string? accessToken, object? body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, AccountRoute);

        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        if (body is not null)
        {
            // With its length, as an app sends it: a body declared too large is refused before it is read.
            request.Content = new StringContent(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8,
                "application/json");
        }

        var response = await server.Client.SendAsync(request, Token);
        var text = await response.Content.ReadAsStringAsync(Token);

        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement, response);
    }

    private static async Task<HttpStatusCode> ReadAccountAsync(WebApiHost<Program> server, string accessToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, AccountRoute);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        return (await server.Client.SendAsync(request, Token)).StatusCode;
    }

    private static async Task<HttpStatusCode> RenewAsync(WebApiHost<Program> server, string renewalToken) =>
        (await server.Client.PostAsJsonAsync(RenewRoute, new { renewalToken }, Token)).StatusCode;

    /// <summary>How many accounts, devices and sessions the account <paramref name="accountId" /> has in the database.</summary>
    private static Task<(int Accounts, int Devices, int Sessions)> RowsOfAsync(WebApiHost<Program> server,
        Guid accountId) =>
        QueryDatabaseAsync(server, async database => (
            await database.Accounts.CountAsync(x => x.PublicId == accountId, Token),
            await database.Devices.CountAsync(x => x.Account.PublicId == accountId, Token),
            await database.DeviceSessions.CountAsync(x => x.Device.Account.PublicId == accountId, Token)));

    private void NothingSecretWasLogged(params string[] secrets)
    {
        foreach (var entry in _logs.Entries)
        {
            foreach (var secret in secrets)
            {
                Assert.DoesNotContain(secret, entry.ToString());
            }
        }
    }

    private static void IsRefusedWith(HttpStatusCode expected, string error,
        (HttpStatusCode Status, JsonElement Body, HttpResponseMessage Response) answer)
    {
        Assert.Equal(expected, answer.Status);
        Assert.Equal(error, answer.Body.GetProperty("errors")[0].GetString());
    }

    private static HubConnection Connect(WebApiHost<Program> server, string token) =>
        new HubConnectionBuilder()
            .WithUrl(new Uri(server.Server.BaseAddress, SyncHub.Path), options =>
            {
                options.HttpMessageHandlerFactory = _ => server.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                options.AccessTokenProvider = () => Task.FromResult<string?>(token);
            })
            .Build();

    [FunctionalFact]
    public async Task GivenTheAccountsPassword_WhenADeviceClosesTheAccount_ThenEveryRecordOfItIsGoneAndItsOtherDevicesAreRefused()
    {
        // Arrange
        var server = Start();
        var graceEmail = NewEmail();
        Heimdall.AddPerson(graceEmail, Password, name: "Grace Hopper");
        var grace = await SignInAsync(server, graceEmail);
        var beforeAda = await QueryDatabaseAsync(server, AccountOwnedTables.CountRowsAsync);
        var email = NewEmail();
        Heimdall.AddPerson(email, Password, name: "Ada Lovelace");
        var closing = await SignInAsync(server, email);
        var other = await SignInAsync(server, email);
        Assert.Equal((1, 2, 2), await RowsOfAsync(server, closing.AccountId));

        // Act
        var answer = await CloseAsync(server, closing.AccessToken, new { password = Password });

        // Assert
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        Assert.Equal(AccountMessages.AccountClosed, answer.Body.GetProperty("messages")[0].GetString());
        Assert.True(answer.Body.GetProperty("data").GetProperty("closed").GetBoolean());
        Assert.Contains("no-store", answer.Response.Headers.CacheControl!.ToString());
        Assert.Equal((0, 0, 0), await RowsOfAsync(server, closing.AccountId));
        // Every table that belongs to an account holds what it held before Ada's account existed: hers are all gone,
        // and the others' are all there.
        Assert.Equal(beforeAda, await QueryDatabaseAsync(server, AccountOwnedTables.CountRowsAsync));
        Assert.Equal((1, 1, 1), await RowsOfAsync(server, grace.AccountId));
        Assert.Equal([closing.AccountId], _canceller.Cancelled);
        // Step 5: the other device, and the closing one, are refused on their next contact, and cannot renew.
        Assert.Equal(HttpStatusCode.Unauthorized, await ReadAccountAsync(server, other.AccessToken));
        Assert.Equal(HttpStatusCode.Unauthorized, await RenewAsync(server, other.RenewalToken));
        Assert.Equal(HttpStatusCode.Unauthorized, await ReadAccountAsync(server, closing.AccessToken));
        Assert.Equal(HttpStatusCode.OK, await ReadAccountAsync(server, grace.AccessToken));
        // The Heimdall identity is not deleted: it signs in again, into a new, empty account.
        var again = await SignInAsync(server, email);
        Assert.NotEqual(closing.AccountId, again.AccountId);
        NothingSecretWasLogged(Password, email, "Ada Lovelace", closing.AccessToken, other.RenewalToken);
    }

    [FunctionalFact]
    public async Task GivenAnAccountThatSyncedItems_WhenItIsClosed_ThenItsItemsAndTheirContentsAreGoneAndOthersStay()
    {
        // Arrange
        var server = Start();
        var graceEmail = NewEmail();
        Heimdall.AddPerson(graceEmail, Password, name: "Grace Hopper");
        var grace = await SignInAsync(server, graceEmail);
        var email = NewEmail();
        Heimdall.AddPerson(email, Password, name: "Ada Lovelace");
        var closing = await SignInAsync(server, email);
        var key = await ItemRequests.ContentKeyOfAccountAsync(server, closing.AccountId);
        var graceKey = await ItemRequests.ContentKeyOfAccountAsync(server, grace.AccountId);
        var itemId = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.OK,
            (await ItemRequests.UploadAsync(server, closing.AccessToken, itemId, [1, 2], key)).Status);
        await ItemRequests.UploadAsync(server, closing.AccessToken, itemId, [3], key, baseRevision: 1);
        await ItemRequests.UploadAsync(server, closing.AccessToken, Guid.NewGuid(), [4], key);
        Assert.Equal(HttpStatusCode.OK,
            (await ItemRequests.UploadAsync(server, grace.AccessToken, itemId, [5], graceKey)).Status);
        var closingContents = Path.Combine(Fixture.StorageRoot, "items", closing.AccountId.ToString("N"));
        var graceContents = Path.Combine(Fixture.StorageRoot, "items", grace.AccountId.ToString("N"));
        Assert.Equal(2, Directory.GetFiles(closingContents).Length);

        // Act
        var answer = await CloseAsync(server, closing.AccessToken, new { password = Password });

        // Assert
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        Assert.False(Directory.Exists(closingContents));
        Assert.Single(Directory.GetFiles(graceContents));
        Assert.Equal(0, await QueryDatabaseAsync(server,
            database => database.Items.CountAsync(x => x.Account.PublicId == closing.AccountId, Token)));
        Assert.Equal(1, await QueryDatabaseAsync(server,
            database => database.Revisions.CountAsync(x => x.Item.Account.PublicId == grace.AccountId, Token)));
    }

    [FunctionalFact]
    public async Task GivenAnIdentityWithTwoFactorAuthentication_WhenItClosesTheAccountWithItsPasswordAndCode_ThenTheAccountIsGone()
    {
        // Arrange
        var server = Start();
        var email = NewEmail();
        Heimdall.AddPerson(email, Password, twoFactor: true);
        var device = await SignInWithCodeAsync(server, email);

        // Act
        var asked = await CloseAsync(server, device.AccessToken, new { password = Password });
        var stillThere = await RowsOfAsync(server, device.AccountId);
        var data = asked.Body.GetProperty("data");
        var answered = await CloseAsync(server, device.AccessToken, new
        {
            challengeToken = data.GetProperty("challengeToken").GetString(),
            code = FakeHeimdall.TwoFactorCode
        });

        // Assert
        Assert.Equal(HttpStatusCode.OK, asked.Status);
        Assert.Equal(AccountMessages.CloseTwoFactorRequired, asked.Body.GetProperty("messages")[0].GetString());
        Assert.True(data.GetProperty("requiresTwoFactor").GetBoolean());
        Assert.False(data.GetProperty("closed").GetBoolean());
        Assert.Equal(["App", "Email"], data.GetProperty("twoFactorMethods").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal((1, 1, 1), stillThere);
        Assert.Equal(HttpStatusCode.OK, answered.Status);
        Assert.Equal((0, 0, 0), await RowsOfAsync(server, device.AccountId));
        NothingSecretWasLogged(Password, FakeHeimdall.TwoFactorCode, data.GetProperty("challengeToken").GetString()!);
    }

    [FunctionalFact]
    public async Task GivenTheAccountsGoogleAccount_WhenItClosesTheAccountWithAFreshGoogleToken_ThenTheAccountIsGone()
    {
        // Arrange
        var server = Start();
        var email = NewEmail();
        var subject = $"google-{Guid.NewGuid():N}";
        var device = await SignInWithGoogleAsync(server, subject, email);
        var idToken = Heimdall.GoogleIdToken(subject, email, nonce: "close-nonce");

        // Act
        var answer = await CloseAsync(server, device.AccessToken, new { idToken, nonce = "close-nonce" });

        // Assert
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        Assert.Equal((0, 0, 0), await RowsOfAsync(server, device.AccountId));
        var sent = Heimdall.Requests.Last(request => request.Path == "/api/auth/google").Body;
        Assert.Equal(JsonValueKind.Null, sent.GetProperty("invitationCode").ValueKind);
        NothingSecretWasLogged(idToken, subject, email);
    }

    [FunctionalFact]
    public async Task GivenAnIdentityWhoseProcessingIsRestricted_WhenItClosesTheAccountWithItsPassword_ThenEveryRecordOfItIsGone()
    {
        // Arrange: Heimdall answers a restricted identity with a subject-rights-only token, which exists so the person
        // can still erase their data.
        var server = Start();
        var graceEmail = NewEmail();
        Heimdall.AddPerson(graceEmail, Password, name: "Grace Hopper");
        var grace = await SignInAsync(server, graceEmail);
        var beforeAda = await QueryDatabaseAsync(server, AccountOwnedTables.CountRowsAsync);
        var email = NewEmail();
        var identity = Heimdall.AddPerson(email, Password, name: "Ada Lovelace");
        var closing = await SignInAsync(server, email);
        var other = await SignInAsync(server, email);
        Heimdall.Restrict(identity);

        // Act
        var answer = await CloseAsync(server, closing.AccessToken, new { password = Password });

        // Assert
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        Assert.Equal(AccountMessages.AccountClosed, answer.Body.GetProperty("messages")[0].GetString());
        Assert.Equal((0, 0, 0), await RowsOfAsync(server, closing.AccountId));
        Assert.Equal(beforeAda, await QueryDatabaseAsync(server, AccountOwnedTables.CountRowsAsync));
        Assert.Equal((1, 1, 1), await RowsOfAsync(server, grace.AccountId));
        Assert.Equal([closing.AccountId], _canceller.Cancelled);
        Assert.Equal(HttpStatusCode.Unauthorized, await ReadAccountAsync(server, other.AccessToken));
        Assert.Equal(HttpStatusCode.Unauthorized, await RenewAsync(server, other.RenewalToken));
        NothingSecretWasLogged(Password, email, "Ada Lovelace", closing.AccessToken, other.RenewalToken);
    }

    [FunctionalFact]
    public async Task GivenAGoogleUserWhoseProcessingIsRestricted_WhenItClosesTheAccountWithGoogle_ThenTheAccountIsGone()
    {
        // Arrange: a Google User's subject-rights-only token carries no security stamp.
        var server = Start();
        var email = NewEmail();
        var subject = $"google-{Guid.NewGuid():N}";
        var device = await SignInWithGoogleAsync(server, subject, email);
        Heimdall.Restrict(Heimdall.GoogleUserOf(subject)!.Value);
        var idToken = Heimdall.GoogleIdToken(subject, email, nonce: "close-nonce");

        // Act
        var answer = await CloseAsync(server, device.AccessToken, new { idToken, nonce = "close-nonce" });

        // Assert
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        Assert.Equal((0, 0, 0), await RowsOfAsync(server, device.AccountId));
        Assert.Equal([device.AccountId], _canceller.Cancelled);
        NothingSecretWasLogged(idToken, subject, email);
    }

    [FunctionalFact]
    public async Task GivenAnIdentityWhoseProcessingIsRestricted_WhenItSignsInWithThatToken_ThenSignInIsStill503AndNothingIsCreated()
    {
        // Arrange: the same subject-rights-only token that closes an account, by password, by code and by Google.
        var server = Start();
        var email = NewEmail();
        Heimdall.Restrict(Heimdall.AddPerson(email, Password));
        var twoFactorEmail = NewEmail();
        Heimdall.Restrict(Heimdall.AddPerson(twoFactorEmail, Password, twoFactor: true));
        var subject = $"google-{Guid.NewGuid():N}";
        var googleEmail = NewEmail();
        Heimdall.Restrict(Heimdall.AddGoogleUser(subject, googleEmail));
        var accounts = await QueryDatabaseAsync(server, database => database.Accounts.CountAsync(Token));

        // Act
        var byPassword = await server.Client.PostAsJsonAsync(SignInRoute,
            new Dictionary<string, object?> { ["email"] = email, ["password"] = Password, ["device"] = Device() }, Token);
        var challenge = await server.Client.PostAsJsonAsync(SignInRoute,
            new Dictionary<string, object?> { ["email"] = twoFactorEmail, ["password"] = Password, ["device"] = Device() },
            Token);
        var challengeToken = JsonDocument.Parse(await challenge.Content.ReadAsStringAsync(Token)).RootElement
            .GetProperty("data").GetProperty("challengeToken").GetString();
        var byCode = await server.Client.PostAsJsonAsync("/api/auth/2fa/verify", new Dictionary<string, object?>
        {
            ["challengeToken"] = challengeToken,
            ["code"] = FakeHeimdall.TwoFactorCode,
            ["device"] = Device()
        }, Token);
        var byGoogle = await server.Client.PostAsJsonAsync(GoogleRoute, new Dictionary<string, object?>
        {
            ["idToken"] = Heimdall.GoogleIdToken(subject, googleEmail, nonce: "sign-in-nonce"),
            ["nonce"] = "sign-in-nonce",
            ["device"] = Device()
        }, Token);

        // Assert
        foreach (var answer in new[] { byPassword, byCode, byGoogle })
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, answer.StatusCode);
            var body = JsonDocument.Parse(await answer.Content.ReadAsStringAsync(Token)).RootElement;
            Assert.Equal(IdentityMessages.SignInUnavailable, body.GetProperty("errors")[0].GetString());
        }

        Assert.Equal(accounts, await QueryDatabaseAsync(server, database => database.Accounts.CountAsync(Token)));
        NothingSecretWasLogged(Password, email, twoFactorEmail, googleEmail, FakeHeimdall.TwoFactorCode);
    }

    [FunctionalFact]
    public async Task GivenAnotherIdentitysGoogleAccount_WhenTheAccountIsClosed_ThenItIsRefusedAndNothingIsDeleted()
    {
        // Arrange
        var server = Start();
        var device = await SignInWithGoogleAsync(server, $"google-{Guid.NewGuid():N}", NewEmail());
        var otherSubject = $"google-{Guid.NewGuid():N}";
        var otherEmail = NewEmail();
        Heimdall.AddGoogleUser(otherSubject, otherEmail);
        var idToken = Heimdall.GoogleIdToken(otherSubject, otherEmail, nonce: "close-nonce");

        // Act
        var answer = await CloseAsync(server, device.AccessToken, new { idToken, nonce = "close-nonce" });

        // Assert
        IsRefusedWith(HttpStatusCode.Forbidden, AccountMessages.CloseWrongIdentity, answer);
        Assert.Equal((1, 1, 1), await RowsOfAsync(server, device.AccountId));
        Assert.Empty(_canceller.Cancelled);
    }

    [FunctionalFact]
    public async Task GivenAGoogleAccountHeimdallDoesNotKnow_WhenTheAccountIsClosed_ThenItIsRefusedAndNoIdentityIsMade()
    {
        // Arrange
        var server = Start();
        var device = await SignInWithGoogleAsync(server, $"google-{Guid.NewGuid():N}", NewEmail());
        var stranger = $"google-{Guid.NewGuid():N}";
        var idToken = Heimdall.GoogleIdToken(stranger, NewEmail(), nonce: "close-nonce");

        // Act
        var answer = await CloseAsync(server, device.AccessToken, new { idToken, nonce = "close-nonce" });

        // Assert
        IsRefusedWith(HttpStatusCode.Forbidden, AccountMessages.CloseWrongIdentity, answer);
        Assert.Null(Heimdall.GoogleUserOf(stranger));
        Assert.Equal((1, 1, 1), await RowsOfAsync(server, device.AccountId));
    }

    [FunctionalFact]
    public async Task GivenTheChallengeOfAnotherIdentity_WhenItIsAnsweredToCloseTheAccount_ThenItIsRefusedAndNothingIsDeleted()
    {
        // Arrange
        var server = Start();
        var adaEmail = NewEmail();
        Heimdall.AddPerson(adaEmail, Password);
        var ada = await SignInAsync(server, adaEmail);
        // Someone holding Ada's access token starts a closure of their own account, with two-factor authentication.
        var mallory = NewEmail();
        Heimdall.AddPerson(mallory, Password, twoFactor: true);
        var malloryDevice = await SignInWithCodeAsync(server, mallory);
        var challenge = (await CloseAsync(server, malloryDevice.AccessToken, new { password = Password })).Body
            .GetProperty("data").GetProperty("challengeToken").GetString();

        // Act
        var answer = await CloseAsync(server, ada.AccessToken,
            new { challengeToken = challenge, code = FakeHeimdall.TwoFactorCode });

        // Assert
        IsRefusedWith(HttpStatusCode.Forbidden, AccountMessages.CloseWrongIdentity, answer);
        Assert.Equal((1, 1, 1), await RowsOfAsync(server, ada.AccountId));
        Assert.Equal((1, 1, 1), await RowsOfAsync(server, malloryDevice.AccountId));
    }

    [FunctionalFact]
    public async Task GivenAWrongPassword_WhenTheAccountIsClosed_ThenItIs403NotTheSessionsEndAndNothingIsDeleted()
    {
        // Arrange
        var server = Start();
        var email = NewEmail();
        Heimdall.AddPerson(email, Password);
        var device = await SignInAsync(server, email);

        // Act
        var answer = await CloseAsync(server, device.AccessToken, new { password = "not the password" });

        // Assert
        IsRefusedWith(HttpStatusCode.Forbidden, AccountMessages.ClosePasswordWrong, answer);
        Assert.Equal((1, 1, 1), await RowsOfAsync(server, device.AccountId));
        Assert.Equal(HttpStatusCode.OK, await ReadAccountAsync(server, device.AccessToken));
        NothingSecretWasLogged("not the password", email);
    }

    [FunctionalFact]
    public async Task GivenAWrongCode_WhenTheChallengeIsAnswered_ThenItIsRefusedAndNothingIsDeleted()
    {
        // Arrange
        var server = Start();
        var email = NewEmail();
        Heimdall.AddPerson(email, Password, twoFactor: true);
        var device = await SignInWithCodeAsync(server, email);
        var challenge = (await CloseAsync(server, device.AccessToken, new { password = Password })).Body
            .GetProperty("data").GetProperty("challengeToken").GetString();

        // Act
        var answer = await CloseAsync(server, device.AccessToken, new { challengeToken = challenge, code = "000000" });

        // Assert
        IsRefusedWith(HttpStatusCode.Forbidden, AccountMessages.CloseCodeWrong, answer);
        Assert.Equal((1, 1, 1), await RowsOfAsync(server, device.AccountId));
    }

    [FunctionalFact]
    public async Task GivenHeimdallUnavailable_WhenTheAccountIsClosed_ThenItIs503AndNothingIsDeleted()
    {
        // Arrange
        var server = Start();
        var email = NewEmail();
        Heimdall.AddPerson(email, Password);
        var device = await SignInAsync(server, email);
        Heimdall.SignInAnswer = () => Results.StatusCode(StatusCodes.Status500InternalServerError);

        // Act
        var answer = await CloseAsync(server, device.AccessToken, new { password = Password });

        // Assert
        IsRefusedWith(HttpStatusCode.ServiceUnavailable, AccountMessages.CloseUnavailable, answer);
        Assert.Equal((1, 1, 1), await RowsOfAsync(server, device.AccountId));
        Assert.Empty(_canceller.Cancelled);
    }

    [FunctionalFact]
    public async Task GivenTheSubscriptionCannotBeCancelled_WhenTheAccountIsClosed_ThenItIs503AndNothingIsDeleted()
    {
        // Arrange
        var server = Start();
        var email = NewEmail();
        Heimdall.AddPerson(email, Password);
        var device = await SignInAsync(server, email);
        _canceller.Fails = true;

        // Act
        var answer = await CloseAsync(server, device.AccessToken, new { password = Password });

        // Assert
        IsRefusedWith(HttpStatusCode.ServiceUnavailable, AccountMessages.CloseUnavailable, answer);
        Assert.Equal((1, 1, 1), await RowsOfAsync(server, device.AccountId));
        Assert.Equal(HttpStatusCode.OK, await ReadAccountAsync(server, device.AccessToken));
    }

    /// <summary>A server that takes payments, whose Moneta is <paramref name="moneta" />: the real canceller asks it.</summary>
    private WebApiHost<Program> StartWithMoneta(FakeMoneta moneta)
    {
        foreach (var (name, value) in FunctionalFixture.PaymentsOn())
        {
            Env.Set(name, value);
        }

        return StartServer(options =>
        {
            options.LoggerProviders.Add(_logs);
            options.ConfigureServices = services =>
                services.AddHttpClient(MonetaBillingRegistration.HttpClientName)
                    .ConfigurePrimaryHttpMessageHandler(() => moneta);
        });
    }

    /// <summary>Gives the account a live paid subscription, as Moneta's events would have (UC-75).</summary>
    private static async Task<string> SubscribeAsync(WebApiHost<Program> server, Guid accountId)
    {
        var subscriptionId = $"sub_{Guid.NewGuid():N}";
        await using var scope = server.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var account = await database.Accounts.SingleAsync(x => x.PublicId == accountId, Token);
        database.Subscriptions.Add(new Subscription
        {
            AccountId = account.Id,
            Source = SubscriptionSource.Paid,
            Plan = Plan.SyncPlus,
            Period = BillingPeriod.Monthly,
            Status = SubscriptionStatus.Active,
            ProviderSubscriptionId = subscriptionId,
            CurrentPeriodEndsAt = DateTimeOffset.UtcNow.AddDays(20),
            UpdatedAt = DateTimeOffset.UtcNow
        });
        await database.SaveChangesAsync(Token);

        return subscriptionId;
    }

    [FunctionalFact]
    public async Task GivenALivePaidSubscription_WhenTheAccountIsClosed_ThenMonetaCancelsItAtOnceAndTheAccountIsGone()
    {
        // Arrange
        var moneta = new FakeMoneta();
        var server = StartWithMoneta(moneta);
        var email = NewEmail();
        Heimdall.AddPerson(email, Password);
        var device = await SignInAsync(server, email);
        var subscriptionId = await SubscribeAsync(server, device.AccountId);

        // Act
        var answer = await CloseAsync(server, device.AccessToken, new { password = Password });

        // Assert
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        var (call, body) = Assert.Single(moneta.Sent);
        Assert.Equal($"POST /subscriptions/{subscriptionId}/cancel", call);
        Assert.Equal("Immediately", JsonDocument.Parse(body!).RootElement.GetProperty("timing").GetString());
        Assert.Equal((0, 0, 0), await RowsOfAsync(server, device.AccountId));
        Assert.Equal(0, await QueryDatabaseAsync(server, database =>
            database.Subscriptions.CountAsync(x => x.ProviderSubscriptionId == subscriptionId, Token)));
        NothingSecretWasLogged(subscriptionId);
    }

    [FunctionalFact]
    public async Task GivenMonetaRefusingASubscriptionItCancelledAlready_WhenTheAccountIsClosed_ThenItIsClosed()
    {
        // Arrange
        var moneta = new FakeMoneta();
        moneta.Refuse(FakeMoneta.Cancel, "subscription-canceled");
        var server = StartWithMoneta(moneta);
        var email = NewEmail();
        Heimdall.AddPerson(email, Password);
        var device = await SignInAsync(server, email);
        var subscriptionId = await SubscribeAsync(server, device.AccountId);

        // Act
        var answer = await CloseAsync(server, device.AccessToken, new { password = Password });

        // Assert
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        Assert.Equal([$"POST /subscriptions/{subscriptionId}/cancel", $"GET /subscriptions/{subscriptionId}"],
            moneta.Calls);
        Assert.Equal((0, 0, 0), await RowsOfAsync(server, device.AccountId));
    }

    [FunctionalFact]
    public async Task GivenMonetaUnavailable_WhenAnAccountWithASubscriptionIsClosed_ThenItIs503AndNothingIsDeleted()
    {
        // Arrange
        var moneta = new FakeMoneta();
        moneta.Unavailable(FakeMoneta.Cancel);
        var server = StartWithMoneta(moneta);
        var email = NewEmail();
        Heimdall.AddPerson(email, Password);
        var device = await SignInAsync(server, email);
        await SubscribeAsync(server, device.AccountId);

        // Act
        var answer = await CloseAsync(server, device.AccessToken, new { password = Password });

        // Assert
        IsRefusedWith(HttpStatusCode.ServiceUnavailable, AccountMessages.CloseUnavailable, answer);
        Assert.Equal((1, 1, 1), await RowsOfAsync(server, device.AccountId));
        Assert.Single(moneta.Calls);
    }

    [FunctionalFact]
    public async Task GivenAnAgentDevice_WhenItClosesTheAccount_ThenItIs403AndNothingIsDeleted()
    {
        // Arrange
        var server = Start();
        var email = NewEmail();
        Heimdall.AddPerson(email, Password);
        var device = await SignInAsync(server, email);
        string agentToken;

        await using (var scope = server.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var stored = await database.Devices.Include(x => x.Account)
                .SingleAsync(x => x.Account.PublicId == device.AccountId, Token);
            stored.Kind = DeviceKind.Agent;
            await database.SaveChangesAsync(Token);
            agentToken = scope.ServiceProvider.GetRequiredService<IAccessTokenIssuer>()
                .Issue(new DeviceSessionIdentity(stored.Account.PublicId, stored.PublicId, DeviceKind.Agent)).Token;
        }

        // Act
        var answer = await CloseAsync(server, agentToken, new { password = Password });

        // Assert
        IsRefusedWith(HttpStatusCode.Forbidden, AccountMessages.AgentDeviceCannotClose, answer);
        Assert.Equal((1, 1, 1), await RowsOfAsync(server, device.AccountId));
        Assert.Equal(1, Heimdall.RequestsTo("/api/auth/login"));
    }

    [FunctionalTheory]
    [InlineData(null)]
    [InlineData("not-a-token")]
    public async Task GivenNoValidAccessToken_WhenAnAccountIsClosed_ThenItIs401AndNothingIsDeleted(string? accessToken)
    {
        // Arrange
        var server = Start();
        var email = NewEmail();
        Heimdall.AddPerson(email, Password);
        var device = await SignInAsync(server, email);

        // Act
        var answer = await CloseAsync(server, accessToken, new { password = Password });

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, answer.Status);
        Assert.Equal((1, 1, 1), await RowsOfAsync(server, device.AccountId));
    }

    [FunctionalFact]
    public async Task GivenNoReauthentication_WhenTheAccountIsClosed_ThenItIs400AndHeimdallIsNotAsked()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);

        // Act
        var answer = await CloseAsync(server, device.Access.Token, new { });

        // Assert
        IsRefusedWith(HttpStatusCode.BadRequest, AccountMessages.ReauthenticationRequired, answer);
        Assert.Empty(Heimdall.Requests);
    }

    [FunctionalFact]
    public async Task GivenAnAccountWithoutAnEmailYet_WhenItsPasswordIsGiven_ThenItIs409AndHeimdallIsNotAsked()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);

        // Act
        var answer = await CloseAsync(server, device.Access.Token, new { password = Password });

        // Assert
        IsRefusedWith(HttpStatusCode.Conflict, AccountMessages.CloseEmailUnknown, answer);
        Assert.Empty(Heimdall.Requests);
    }

    [FunctionalFact]
    public async Task GivenABodyTooLarge_WhenTheAccountIsClosed_ThenItIs413()
    {
        // Arrange
        var server = Start();
        var device = await SignInDeviceAsync(server);

        // Act
        var answer = await CloseAsync(server, device.Access.Token,
            new { password = new string('p', AuthController.MaximumBodyBytes) });

        // Assert
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, answer.Status);
    }

    [FunctionalFact]
    public async Task GivenTheAccountsDevicesConnectedLive_WhenTheAccountIsClosed_ThenTheyAreToldAndDisconnectedAndAnotherAccountsStays()
    {
        // Arrange
        var server = Start();
        var email = NewEmail();
        Heimdall.AddPerson(email, Password);
        var closing = await SignInAsync(server, email);
        var other = await SignInAsync(server, email);
        var strangerDevice = await SignInDeviceAsync(server);
        await using var connection = Connect(server, other.AccessToken);
        await using var stranger = Connect(server, strangerDevice.Access.Token);
        var told = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.On<JsonElement>(SyncHubLiveConnections.DeviceSignedOut, payload => told.TrySetResult(payload));
        connection.Closed += _ =>
        {
            closed.TrySetResult();

            return Task.CompletedTask;
        };
        await connection.StartAsync(Token);
        await stranger.StartAsync(Token);
        // The hub records the connection once it is connected: closing waits for that.
        var connections = server.Services.GetRequiredService<SyncHubConnections>();
        var deadline = DateTime.UtcNow.AddSeconds(10);

        while (DateTime.UtcNow < deadline && connections.Of(closing.AccountId).Count == 0)
        {
            await Task.Delay(50, Token);
        }

        // Act
        var answer = await CloseAsync(server, closing.AccessToken, new { password = Password });

        // Assert
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        var payload = await told.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
        Assert.Equal(SyncHubLiveConnections.AccountClosed, payload.GetProperty("reason").GetString());
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
        Assert.Equal(HubConnectionState.Disconnected, connection.State);
        Assert.Empty(connections.Of(closing.AccountId));
        Assert.Equal(HubConnectionState.Connected, stranger.State);
        Assert.Single(connections.Of(strangerDevice.AccountId));
    }

    /// <summary>The subscription's cancellation: records the accounts it cancelled, and fails when told to.</summary>
    private sealed class Canceller : ISubscriptionCanceller
    {
        private readonly List<Guid> _cancelled = [];

        public bool Fails { get; set; }

        public IReadOnlyList<Guid> Cancelled
        {
            get
            {
                lock (_cancelled)
                {
                    return [.. _cancelled];
                }
            }
        }

        public Task<bool> CancelAsync(Guid accountId, CancellationToken cancellationToken)
        {
            if (Fails)
            {
                return Task.FromResult(false);
            }

            lock (_cancelled)
            {
                _cancelled.Add(accountId);
            }

            return Task.FromResult(true);
        }
    }
}
