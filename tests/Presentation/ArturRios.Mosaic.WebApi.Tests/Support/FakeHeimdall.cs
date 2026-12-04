using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using ArturRios.Jwt;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.WebApi.Tests.Support;

/// <summary>
///     A stand-in for Heimdall on a real local port, since the server reaches Heimdall over HTTP. It answers the
///     readiness probe, publishes an ES256 key set, and plays Heimdall's invitation check, registration and sign-in
///     in one scope, with Heimdall's own messages, the way its contract describes them.
/// </summary>
/// <remarks>
///     A test can replace an endpoint's answer (<see cref="RegisterAnswer" />, <see cref="SignInAnswer" />,
///     <see cref="CheckAnswer" />) to play Heimdall failing; <see cref="Reset" /> puts everything back.
/// </remarks>
public sealed class FakeHeimdall : IAsyncDisposable
{
    public const string JwksPath = ".well-known/jwks.json";
    public const string Issuer = "heimdall-functional-tests";
    public const string Audience = "heimdall-functional-tests-persons";

    /// <summary>The invitation code Heimdall accepts until it is used.</summary>
    public const string ValidCode = "MOSA-ICIN-VITE";

    // Heimdall's own messages (its AuthMessages and PersonFieldRules).
    public const string InvalidCodeMessage = "This invitation code is not valid.";
    public const string AlreadyRegisteredMessage = "This address already has an account. Sign in instead.";
    public const string NameRequiredMessage = "Name is required.";
    public const string EmailInvalidMessage = "Email is not valid.";
    public const string PasswordTooShortMessage = "Password must be at least 8 characters.";
    public const string InvalidCredentialsMessage = "Invalid credentials.";

    public static readonly Guid ScopeId = Guid.Parse("5b7c9d1e-2f3a-4b5c-8d9e-0f1a2b3c4d5e");

    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web);

    private readonly ECDsa _ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly JwtKey _key;
    private readonly ConcurrentDictionary<string, (string Password, Guid PersonId)> _people =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool> _usedCodes = new(StringComparer.Ordinal);
    private WebApplication? _app;

    public FakeHeimdall() => _key = JwtKey.FromEcPrivateKeyPem(_ec.ExportPkcs8PrivateKeyPem());

    public int ReadinessStatus { get; set; } = StatusCodes.Status200OK;

    public Uri BaseUrl { get; private set; } = new("http://127.0.0.1/");

    /// <summary>Replaces the invitation check's answer.</summary>
    public Func<IResult>? CheckAnswer { get; set; }

    /// <summary>Replaces the registration's answer.</summary>
    public Func<IResult>? RegisterAnswer { get; set; }

    /// <summary>Replaces the sign-in's answer.</summary>
    public Func<IResult>? SignInAnswer { get; set; }

    /// <summary>The requests Heimdall received on its auth endpoints: path, headers and JSON body.</summary>
    public ConcurrentQueue<(string Path, IHeaderDictionary Headers, JsonElement Body)> Requests { get; } = new();

    public int RequestsTo(string path) => Requests.Count(request => request.Path == path);

    /// <summary>The identity Heimdall registered for <paramref name="email" />, if any.</summary>
    public Guid? PersonOf(string email) => _people.TryGetValue(email, out var person) ? person.PersonId : null;

    /// <summary>Registers an identity directly, as if it had registered before.</summary>
    public Guid AddPerson(string email, string password)
    {
        var id = Guid.NewGuid();
        _people[email] = (password, id);

        return id;
    }

    /// <summary>A token Heimdall would sign, with <paramref name="claims" /> and its own key.</summary>
    public string SignToken(Dictionary<string, string> claims, string? audience = null) =>
        new JwtHandler().CreateToken(new JwtConfiguration(3600, Issuer, audience ?? Audience, string.Empty, claims)
        {
            Algorithm = JwtAlgorithms.ES256,
            Keys = [_key],
            SigningKeyId = _key.Id
        });

    /// <summary>A User of Mosaic's scope's token claims.</summary>
    public static Dictionary<string, string> UserClaims(Guid personId) => new()
    {
        ["id"] = personId.ToString(),
        ["role"] = "3",
        ["scopeId"] = ScopeId.ToString(),
        ["name"] = "Ada"
    };

    public void Reset()
    {
        ReadinessStatus = StatusCodes.Status200OK;
        CheckAnswer = null;
        RegisterAnswer = null;
        SignInAnswer = null;
        _people.Clear();
        _usedCodes.Clear();
        Requests.Clear();
    }

    public async Task StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();

        _app = builder.Build();
        _app.MapGet("/healthcheck/ready", () => Results.StatusCode(ReadinessStatus));
        _app.MapGet("/" + JwksPath, () => Results.Content(JwksDocument.From([_key.ToPublicKey()]), "application/json"));
        _app.MapPost("/api/auth/invitations/check", async (HttpContext context) =>
        {
            var body = await ReadAsync(context, "/api/auth/invitations/check");

            return CheckAnswer?.Invoke() ?? Data(new { valid = IsUsable(body), expiresAt = DateTimeOffset.UtcNow.AddDays(7) });
        });
        _app.MapPost("/api/auth/register", async (HttpContext context) =>
        {
            var body = await ReadAsync(context, "/api/auth/register");

            return RegisterAnswer?.Invoke() ?? Register(body);
        });
        _app.MapPost("/api/auth/login", async (HttpContext context) =>
        {
            var body = await ReadAsync(context, "/api/auth/login");

            return SignInAnswer?.Invoke() ?? SignIn(body);
        });

        await _app.StartAsync();

        BaseUrl = new Uri(_app.Urls.First() + "/");
    }

    /// <summary>Heimdall's envelope with <paramref name="data" />.</summary>
    public static IResult Data(object? data, int status = StatusCodes.Status200OK, params string[] messages) =>
        Results.Json(new { data, messages, errors = Array.Empty<string>(), success = true }, s_json, statusCode: status);

    /// <summary>Heimdall's envelope with <paramref name="errors" />.</summary>
    public static IResult Errors(int status, params string[] errors) =>
        Results.Json(new { data = (object?)null, messages = Array.Empty<string>(), errors, success = false }, s_json,
            statusCode: status);

    private async Task<JsonElement> ReadAsync(HttpContext context, string path)
    {
        var body = await JsonSerializer.DeserializeAsync<JsonElement>(context.Request.Body, s_json);
        Requests.Enqueue((path, new HeaderDictionary(context.Request.Headers.ToDictionary()), body));

        return body;
    }

    private static string? Text(JsonElement body, string name) =>
        body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool InScope(JsonElement body) =>
        Guid.TryParse(Text(body, "scopeId"), out var scope) && scope == ScopeId;

    private bool IsUsable(JsonElement body) =>
        InScope(body) && Text(body, "code") == ValidCode && !_usedCodes.ContainsKey(ValidCode);

    private IResult Register(JsonElement body)
    {
        var name = Text(body, "name") ?? string.Empty;
        var email = Text(body, "email") ?? string.Empty;
        var password = Text(body, "password") ?? string.Empty;
        List<string> errors = [];

        if (string.IsNullOrWhiteSpace(name))
        {
            errors.Add(NameRequiredMessage);
        }

        if (!email.Contains('@'))
        {
            errors.Add(EmailInvalidMessage);
        }

        if (password.Length < 8)
        {
            errors.Add(PasswordTooShortMessage);
        }

        if (errors.Count > 0)
        {
            return Errors(StatusCodes.Status400BadRequest, [.. errors]);
        }

        if (!InScope(body) || Text(body, "invitationCode") != ValidCode || _usedCodes.ContainsKey(ValidCode))
        {
            return Errors(StatusCodes.Status400BadRequest, InvalidCodeMessage);
        }

        if (_people.ContainsKey(email))
        {
            return Errors(StatusCodes.Status409Conflict, AlreadyRegisteredMessage);
        }

        var personId = AddPerson(email, password);
        _usedCodes[ValidCode] = true;

        return Data(new { personId }, StatusCodes.Status201Created, "Your account is ready. You can sign in now.");
    }

    private IResult SignIn(JsonElement body)
    {
        var email = Text(body, "email") ?? string.Empty;

        if (!InScope(body) || !_people.TryGetValue(email, out var person) || person.Password != Text(body, "password"))
        {
            return Errors(StatusCodes.Status401Unauthorized, InvalidCredentialsMessage);
        }

        return Data(new
        {
            token = SignToken(UserClaims(person.PersonId)),
            expiresAt = DateTimeOffset.UtcNow.AddHours(1),
            emailVerified = false,
            requiresTwoFactor = false,
            challengeToken = (string?)null,
            availableMethods = Array.Empty<string>(),
            processingRestricted = false
        });
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }

        _ec.Dispose();
    }
}
