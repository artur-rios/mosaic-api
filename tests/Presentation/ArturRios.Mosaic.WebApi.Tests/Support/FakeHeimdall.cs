using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ArturRios.Jwt;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.WebApi.Tests.Support;

/// <summary>
///     A stand-in for Heimdall on a real local port, since the server reaches Heimdall over HTTP. It answers the
///     readiness probe, publishes an ES256 key set, and plays Heimdall's invitation check, registration, sign-in,
///     two-factor challenges, Google sign-in and password recovery in one scope, with Heimdall's own messages, the way
///     its contract describes them.
/// </summary>
/// <remarks>
///     A test can replace an endpoint's answer (<see cref="RegisterAnswer" />, <see cref="SignInAnswer" />,
///     <see cref="CheckAnswer" />, <see cref="VerifyAnswer" />, <see cref="ResendAnswer" />) to play Heimdall failing;
///     <see cref="Reset" /> puts everything back. An identity added with a two-factor code is answered with a
///     challenge, which <see cref="TwoFactorCode" />, or <see cref="RecoveryCode" /> once, completes. Google plays no
///     part: <see cref="GoogleIdToken" /> makes the ID tokens Google would issue, which the Google sign-in accepts
///     once each, as Heimdall's does (FR-GO-21 there). A password recovery for an identity of the scope, or with
///     <c>scopeAdmin</c> for the administrator owning it (FR-PR-09 there), "mails" a reset token, which
///     <see cref="MailedResetToken" /> reads as the email's link would carry it; one for any other address mails
///     nothing, and is answered the same (UC-12 there). An identity reads its own record, with its name and
///     email, with the token its sign-in returned (UC-07 and UC-27 there); <see cref="ProfileAnswer" /> replaces that
///     answer.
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
    public const string TwoFactorRequiredMessage = "Two-factor verification required.";
    public const string ChallengeInvalidMessage = "The two-factor challenge is invalid or has expired. Log in again.";
    public const string FactorInvalidMessage = "The code or recovery code is missing, incorrect, or already used.";
    public const string ChallengeCodeResentMessage = "If the challenge is still valid, a new code has been sent.";
    public const string GoogleAuthenticationFailedMessage = "Google authentication failed.";
    public const string GoogleSignInUnavailableMessage = "Google sign-in is not available for this scope.";
    public const string GoogleEmailNotVerifiedMessage = "Google sign-up requires a verified email address.";
    public const string InvitationOnlyMessage = "This scope accepts registrations by invitation only.";
    public const string EmailAlreadyExistsMessage = "A person with this email already exists.";
    public const string EmailRequiredMessage = "Email is required.";
    public const string PasswordRequiredMessage = "Password is required.";
    public const string PasswordRecoveryRequestedMessage = "If the email exists, a reset link has been sent.";
    public const string PasswordResetSuccessfulMessage = "Password reset successfully.";
    public const string TokenInvalidMessage = "Invalid token.";
    public const string TokenExpiredMessage = "Token expired.";
    public const string TokenAlreadyUsedMessage = "Token already used.";
    public const string TokenRequiredMessage = "Token is required.";
    public const string SubjectRightsOnlySignInMessage =
        "Signed in with access limited to your data-protection rights, because processing of your identity is restricted.";

    /// <summary>The audience of the subject-rights-only token Heimdall answers a restricted identity's sign-in with.</summary>
    public const string SubjectRightsAudience = Audience + ".subject-rights";

    /// <summary>The code an identity with two-factor authentication answers its challenges with.</summary>
    public const string TwoFactorCode = "246810";

    /// <summary>The name a person or a Google User has unless a test gives another.</summary>
    public const string DefaultName = "Ada Lovelace";

    /// <summary>Heimdall's refusal of a read of someone else's record.</summary>
    public const string NotAuthorizedToViewPersonMessage = "You are not authorized to view this person.";

    /// <summary>The recovery code an identity with two-factor authentication can spend once.</summary>
    public const string RecoveryCode = "RECO-VERY-CODE-2468";

    public static readonly Guid ScopeId = Guid.Parse("5b7c9d1e-2f3a-4b5c-8d9e-0f1a2b3c4d5e");

    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web);

    private readonly ECDsa _ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly JwtKey _key;
    private readonly ConcurrentDictionary<string, (string Password, Guid PersonId, bool TwoFactor)> _people =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<Guid, (string Name, string Email)> _profiles = new();
    private readonly ConcurrentDictionary<string, (string Password, Guid PersonId, bool TwoFactor)> _admins =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<Guid, AdminKind> _adminKinds = new();
    private readonly ConcurrentDictionary<string, bool> _mailedAdminResets = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<Guid, bool> _googleUserIds = new();
    private readonly ConcurrentDictionary<Guid, bool> _restricted = new();
    private readonly ConcurrentDictionary<string, Guid> _challenges = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, bool> _spentRecoveryCodes = new();
    private readonly ConcurrentDictionary<string, bool> _usedCodes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, GoogleClaims> _googleTokens = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, bool> _spentGoogleTokens = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Guid> _googleUsers = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _mailedResetTokens = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (string Email, bool Admin, bool Used)> _resetTokens =
        new(StringComparer.Ordinal);
    private volatile bool _resetTokensExpired;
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

    /// <summary>Replaces the answer to a challenge's code.</summary>
    public Func<IResult>? VerifyAnswer { get; set; }

    /// <summary>Replaces the answer to a request for a new email code.</summary>
    public Func<IResult>? ResendAnswer { get; set; }

    /// <summary>Replaces the Google sign-in's answer.</summary>
    public Func<IResult>? GoogleAnswer { get; set; }

    /// <summary>Replaces the answer to a password recovery request.</summary>
    public Func<IResult>? RecoveryAnswer { get; set; }

    /// <summary>Replaces the answer to a password reset.</summary>
    public Func<IResult>? ResetAnswer { get; set; }

    /// <summary>Replaces the answer to an identity reading its own record.</summary>
    public Func<IResult>? ProfileAnswer { get; set; }

    /// <summary>Whether Google Sign-In is turned on for Mosaic's scope (UC-24 there).</summary>
    public bool GoogleSignInEnabled { get; set; } = true;

    /// <summary>The requests Heimdall received on its auth endpoints: path, headers and JSON body.</summary>
    public ConcurrentQueue<(string Path, IHeaderDictionary Headers, JsonElement Body)> Requests { get; } = new();

    public int RequestsTo(string path) => Requests.Count(request => request.Path == path);

    /// <summary>The reads of an identity's own record Heimdall received, kept apart from <see cref="Requests" />: path and headers.</summary>
    public ConcurrentQueue<(string Path, IHeaderDictionary Headers)> ProfileReads { get; } = new();

    /// <summary>The identity Heimdall registered for <paramref name="email" />, if any.</summary>
    public Guid? PersonOf(string email) => _people.TryGetValue(email, out var person) ? person.PersonId : null;

    /// <summary>
    ///     Registers an identity directly, as if it had registered before; with <paramref name="twoFactor" />, its
    ///     sign-ins are answered with a challenge.
    /// </summary>
    public Guid AddPerson(string email, string password, bool twoFactor = false, string name = DefaultName)
    {
        var id = Guid.NewGuid();
        _people[email] = (password, id, twoFactor);
        _profiles[id] = (name, email);

        return id;
    }

    /// <summary>
    ///     Registers an administrator directly, in Heimdall's administrators' namespace, apart from its Users (FR-PE-09
    ///     there): signed in without a scope, with a token of a Scope Admin owning Mosaic's scope, of a Scope Admin of
    ///     another scope, or of a System Admin.
    /// </summary>
    public Guid AddAdmin(string email, string password, AdminKind kind = AdminKind.Owner, bool twoFactor = false,
        string name = DefaultName)
    {
        var id = Guid.NewGuid();
        _admins[email] = (password, id, twoFactor);
        _adminKinds[id] = kind;
        _profiles[id] = (name, email);

        return id;
    }

    /// <summary>Whether Heimdall mailed an administrator a link to its own reset page.</summary>
    public bool MailedAdminReset(string email) => _mailedAdminResets.ContainsKey(email);

    /// <summary>A Scope Admin's token claims, owning <paramref name="scopeId" />.</summary>
    public static Dictionary<string, string> ScopeAdminClaims(Guid personId, Guid scopeId) => new()
    {
        ["id"] = personId.ToString(),
        ["role"] = "2",
        ["ownedScopeIds"] = scopeId.ToString(),
        ["name"] = "Ada"
    };

    /// <summary>
    ///     Restricts the processing of <paramref name="identityId" /> (NFR-24 there): its sign-ins, by password, code or
    ///     Google, are answered with a subject-rights-only token and <c>processingRestricted: true</c>.
    /// </summary>
    public void Restrict(Guid identityId) => _restricted[identityId] = true;

    /// <summary>Changes the name and email Heimdall holds for <paramref name="identityId" />, as an edit of the profile there would.</summary>
    public void ChangeProfile(Guid identityId, string name, string email) => _profiles[identityId] = (name, email);

    /// <summary>The Google User Heimdall holds for the Google account <paramref name="subject" />, if any.</summary>
    public Guid? GoogleUserOf(string subject) => _googleUsers.TryGetValue(subject, out var id) ? id : null;

    /// <summary>A Google User that signed up before, for the Google account <paramref name="subject" />.</summary>
    public Guid AddGoogleUser(string subject, string email = "google.user@example.com", string name = DefaultName)
    {
        var id = Guid.NewGuid();
        _googleUsers[subject] = id;
        _googleUserIds[id] = true;
        _profiles[id] = (name, email);

        return id;
    }

    /// <summary>
    ///     An ID token Google would issue for the Google account <paramref name="subject" />, with the
    ///     <paramref name="nonce" /> the app asked it for: a JWT's shape, whose claims mosaic-api can read but not trust.
    /// </summary>
    public string GoogleIdToken(string subject, string email, bool emailVerified = true, string? nonce = null,
        string? name = DefaultName)
    {
        static string Encode(object value) =>
            Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(value)).TrimEnd('=').Replace('+', '-')
                .Replace('/', '_');

        var token = string.Join('.', Encode(new { alg = "RS256", kid = "google-key" }),
            Encode(new { sub = subject, email, email_verified = emailVerified, nonce, jti = Guid.NewGuid() }),
            Convert.ToBase64String(Encoding.UTF8.GetBytes("google's signature")));
        _googleTokens[token] = new GoogleClaims(subject, email, emailVerified, nonce, name);

        return token;
    }

    /// <summary>The reset token last mailed to <paramref name="email" />, as its link carries it; null when none was.</summary>
    public string? MailedResetToken(string email) => _mailedResetTokens.TryGetValue(email, out var token) ? token : null;

    /// <summary>Lets every reset token mailed so far expire.</summary>
    public void ExpireResetTokens() => _resetTokensExpired = true;

    /// <summary>Lets every outstanding challenge expire.</summary>
    public void ExpireChallenges() => _challenges.Clear();

    /// <summary>A token Heimdall would sign, with <paramref name="claims" /> and its own key.</summary>
    public string SignToken(Dictionary<string, string> claims, string? audience = null) =>
        new JwtHandler().CreateToken(new JwtConfiguration(3600, Issuer, audience ?? Audience, string.Empty, claims)
        {
            Algorithm = JwtAlgorithms.ES256,
            Keys = [_key],
            SigningKeyId = _key.Id
        });

    /// <summary>A token with <paramref name="claims" /> that this Heimdall did not sign: another key's.</summary>
    public static string ForgedToken(Dictionary<string, string> claims)
    {
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var key = JwtKey.FromEcPrivateKeyPem(ec.ExportPkcs8PrivateKeyPem());

        return new JwtHandler().CreateToken(new JwtConfiguration(3600, Issuer, Audience, string.Empty, claims)
        {
            Algorithm = JwtAlgorithms.ES256,
            Keys = [key],
            SigningKeyId = key.Id
        });
    }

    /// <summary>
    ///     A token this Heimdall signed with <paramref name="claims" /> that lasts one second: expired for a server whose
    ///     clock runs ahead.
    /// </summary>
    public string ExpiredToken(Dictionary<string, string> claims) =>
        new JwtHandler().CreateToken(new JwtConfiguration(1, Issuer, Audience, string.Empty, claims)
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
        VerifyAnswer = null;
        ResendAnswer = null;
        GoogleAnswer = null;
        RecoveryAnswer = null;
        ResetAnswer = null;
        ProfileAnswer = null;
        GoogleSignInEnabled = true;
        _people.Clear();
        _profiles.Clear();
        _admins.Clear();
        _adminKinds.Clear();
        _mailedAdminResets.Clear();
        _googleUserIds.Clear();
        _restricted.Clear();
        _challenges.Clear();
        _spentRecoveryCodes.Clear();
        _usedCodes.Clear();
        _googleTokens.Clear();
        _spentGoogleTokens.Clear();
        _googleUsers.Clear();
        _mailedResetTokens.Clear();
        _resetTokens.Clear();
        _resetTokensExpired = false;
        Requests.Clear();
        ProfileReads.Clear();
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
        _app.MapPost("/api/auth/2fa/verify", async (HttpContext context) =>
        {
            var body = await ReadAsync(context, "/api/auth/2fa/verify");

            return VerifyAnswer?.Invoke() ?? Verify(body);
        });
        _app.MapPost("/api/auth/2fa/challenge/resend", async (HttpContext context) =>
        {
            await ReadAsync(context, "/api/auth/2fa/challenge/resend");

            return ResendAnswer?.Invoke() ?? Data(null, StatusCodes.Status200OK, ChallengeCodeResentMessage);
        });

        _app.MapPost("/api/auth/google", async (HttpContext context) =>
        {
            var body = await ReadAsync(context, "/api/auth/google");

            return GoogleAnswer?.Invoke() ?? GoogleSignIn(body);
        });

        _app.MapPost("/api/auth/password-recovery", async (HttpContext context) =>
        {
            var body = await ReadAsync(context, "/api/auth/password-recovery");

            return RecoveryAnswer?.Invoke() ?? RequestPasswordReset(body);
        });

        _app.MapPost("/api/auth/password-reset", async (HttpContext context) =>
        {
            var body = await ReadAsync(context, "/api/auth/password-reset");

            return ResetAnswer?.Invoke() ?? ResetPassword(body);
        });

        _app.MapGet("/api/persons/{id:guid}", async (HttpContext context, Guid id) =>
        {
            Record(context, "/api/persons");

            return ProfileAnswer?.Invoke() ?? await OwnRecordAsync(context, id, googleUser: false);
        });

        _app.MapGet("/api/scopes/{scopeId:guid}/google-users/{id:guid}", async (HttpContext context, Guid scopeId, Guid id) =>
        {
            Record(context, "/api/google-users");

            return ProfileAnswer?.Invoke()
                   ?? (scopeId == ScopeId
                       ? await OwnRecordAsync(context, id, googleUser: true)
                       : Errors(StatusCodes.Status404NotFound, "Google user not found."));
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

    private void Record(HttpContext context, string path) =>
        ProfileReads.Enqueue((path, new HeaderDictionary(context.Request.Headers.ToDictionary())));

    /// <summary>
    ///     UC-07 and UC-27 there: an identity reads its own record with its own token. The token is Heimdall's when its
    ///     signature checks out against this Heimdall's key; anyone else's record, or a record of the other kind, is refused.
    /// </summary>
    private async Task<IResult> OwnRecordAsync(HttpContext context, Guid id, bool googleUser)
    {
        var header = context.Request.Headers.Authorization.ToString();

        if (!header.StartsWith("Bearer ", StringComparison.Ordinal)
            || !await new JwtHandler().IsTokenValidAsync(header["Bearer ".Length..], [_key.ToPublicKey()]))
        {
            return Errors(StatusCodes.Status401Unauthorized, "Unauthorized.");
        }

        var caller = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ReadJwtToken(header["Bearer ".Length..])
            .Claims.FirstOrDefault(claim => claim.Type == "id")?.Value;

        if (caller != id.ToString() || _googleUserIds.ContainsKey(id) != googleUser || !_profiles.TryGetValue(id, out var profile))
        {
            return Errors(StatusCodes.Status403Forbidden, NotAuthorizedToViewPersonMessage);
        }

        return googleUser
            ? Data(new { id, googleId = "google-subject", profile.Name, profile.Email, emailVerified = true, scopeId = ScopeId })
            : Data(new { id, profile.Name, profile.Email, role = 3, emailVerified = true, scopeId = ScopeId });
    }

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

        var personId = AddPerson(email, password, name: name.Trim());
        _usedCodes[ValidCode] = true;

        return Data(new { personId }, StatusCodes.Status201Created, "Your account is ready. You can sign in now.");
    }

    private IResult SignIn(JsonElement body)
    {
        var email = Text(body, "email") ?? string.Empty;
        var admin = !body.TryGetProperty("scopeId", out _);

        // Without a scope it signs an administrator in, as Heimdall does (FR-AU-02 there); its Users never.
        if ((admin ? !_admins.TryGetValue(email, out var person) : !InScope(body) || !_people.TryGetValue(email, out person))
            || person.Password != Text(body, "password"))
        {
            return Errors(StatusCodes.Status401Unauthorized, InvalidCredentialsMessage);
        }

        if (person.TwoFactor)
        {
            var challenge = $"challenge-{Guid.NewGuid():N}";
            _challenges[challenge] = person.PersonId;

            return Data(new
            {
                token = (string?)null,
                requiresTwoFactor = true,
                challengeToken = challenge,
                availableMethods = new[] { "App", "Email" },
                processingRestricted = false
            }, StatusCodes.Status200OK, TwoFactorRequiredMessage);
        }

        return SignedIn(person.PersonId);
    }

    private IResult Verify(JsonElement body)
    {
        if (Text(body, "challengeToken") is not { } challenge || !_challenges.TryGetValue(challenge, out var personId))
        {
            return Errors(StatusCodes.Status401Unauthorized, ChallengeInvalidMessage);
        }

        var code = Text(body, "code");
        var recovery = Text(body, "recoveryCode");
        var accepted = code == TwoFactorCode
                       || (code is null && recovery == RecoveryCode && _spentRecoveryCodes.TryAdd(personId, true));

        if (!accepted)
        {
            return Errors(StatusCodes.Status401Unauthorized, FactorInvalidMessage);
        }

        _challenges.TryRemove(challenge, out _);

        return SignedIn(personId);
    }

    /// <summary>UC-25 there, in its order: the token, the scope, then a sign-up's verified address, code and address.</summary>
    private IResult GoogleSignIn(JsonElement body)
    {
        var token = Text(body, "idToken") ?? string.Empty;
        var nonce = Text(body, "nonce");

        if (!_googleTokens.TryGetValue(token, out var claims)
            || (!string.IsNullOrEmpty(nonce) && claims.Nonce != nonce)
            || !_spentGoogleTokens.TryAdd(token, true))
        {
            return Errors(StatusCodes.Status401Unauthorized, GoogleAuthenticationFailedMessage);
        }

        if (!InScope(body) || !GoogleSignInEnabled)
        {
            return Errors(StatusCodes.Status403Forbidden, GoogleSignInUnavailableMessage);
        }

        if (_googleUsers.TryGetValue(claims.Subject, out var existing))
        {
            return SignedIn(existing);
        }

        if (!claims.EmailVerified)
        {
            return Errors(StatusCodes.Status403Forbidden, GoogleEmailNotVerifiedMessage);
        }

        var code = Text(body, "invitationCode");

        if (string.IsNullOrWhiteSpace(code))
        {
            return Errors(StatusCodes.Status403Forbidden, InvitationOnlyMessage);
        }

        if (code != ValidCode || _usedCodes.ContainsKey(ValidCode))
        {
            return Errors(StatusCodes.Status400BadRequest, InvalidCodeMessage);
        }

        if (_people.ContainsKey(claims.Email))
        {
            return Errors(StatusCodes.Status409Conflict, EmailAlreadyExistsMessage);
        }

        _usedCodes[ValidCode] = true;

        return SignedIn(AddGoogleUser(claims.Subject, claims.Email, claims.Name ?? string.Empty));
    }

    /// <summary>
    ///     UC-12 there: the same answer for every well-formed address; a link only to a User of the scope, or, with
    ///     <c>scopeAdmin</c>, only to the Scope Admin owning it, never a User of the same address, with the scope's link
    ///     (FR-PR-09 there); asked without a scope, to an administrator, whose link opens Heimdall's own page (FR-SR-10
    ///     there).
    /// </summary>
    private IResult RequestPasswordReset(JsonElement body)
    {
        var email = Text(body, "email") ?? string.Empty;

        if (string.IsNullOrWhiteSpace(email))
        {
            return Errors(StatusCodes.Status400BadRequest, EmailRequiredMessage);
        }

        if (!email.Contains('@'))
        {
            return Errors(StatusCodes.Status400BadRequest, EmailInvalidMessage);
        }

        if (!body.TryGetProperty("scopeId", out _))
        {
            if (_admins.ContainsKey(email))
            {
                _mailedAdminResets[email] = true;
            }
        }
        else if (InScope(body) && body.TryGetProperty("scopeAdmin", out var scopeAdmin)
                 && scopeAdmin.ValueKind == JsonValueKind.True)
        {
            if (_admins.TryGetValue(email, out var admin) && _adminKinds[admin.PersonId] == AdminKind.Owner)
            {
                MailResetToken(email, admin: true);
            }
        }
        else if (InScope(body) && _people.ContainsKey(email))
        {
            MailResetToken(email, admin: false);
        }

        return Data(new { }, StatusCodes.Status200OK, PasswordRecoveryRequestedMessage);
    }

    private void MailResetToken(string email, bool admin)
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(36)).Replace('+', '-').Replace('/', '_');
        _resetTokens[token] = (email, admin, false);
        _mailedResetTokens[email] = token;
    }

    /// <summary>UC-13 there: the token's own refusals named, then the new password set and the token spent.</summary>
    private IResult ResetPassword(JsonElement body)
    {
        var token = Text(body, "token") ?? string.Empty;
        var password = Text(body, "newPassword") ?? string.Empty;
        List<string> errors = [];

        if (string.IsNullOrWhiteSpace(token))
        {
            errors.Add(TokenRequiredMessage);
        }

        if (string.IsNullOrWhiteSpace(password))
        {
            errors.Add(PasswordRequiredMessage);
        }
        else if (password.Length < 8)
        {
            errors.Add(PasswordTooShortMessage);
        }

        if (errors.Count > 0)
        {
            return Errors(StatusCodes.Status400BadRequest, [.. errors]);
        }

        if (!_resetTokens.TryGetValue(token, out var issued)
            || !(issued.Admin ? _admins : _people).TryGetValue(issued.Email, out var person))
        {
            return Errors(StatusCodes.Status400BadRequest, TokenInvalidMessage);
        }

        if (_resetTokensExpired)
        {
            return Errors(StatusCodes.Status400BadRequest, TokenExpiredMessage);
        }

        if (issued.Used || !_resetTokens.TryUpdate(token, issued with { Used = true }, issued))
        {
            return Errors(StatusCodes.Status400BadRequest, TokenAlreadyUsedMessage);
        }

        (issued.Admin ? _admins : _people)[issued.Email] = person with { Password = password };

        return Data(new { }, StatusCodes.Status200OK, PasswordResetSuccessfulMessage);
    }

    private Dictionary<string, string> ClaimsOf(Guid personId) => _adminKinds.TryGetValue(personId, out var kind)
        ? kind switch
        {
            AdminKind.Owner => ScopeAdminClaims(personId, ScopeId),
            AdminKind.OtherScope => ScopeAdminClaims(personId, Guid.NewGuid()),
            _ => new Dictionary<string, string> { ["id"] = personId.ToString(), ["role"] = "1", ["name"] = "Ada" }
        }
        : UserClaims(personId);

    private IResult SignedIn(Guid personId) => _restricted.ContainsKey(personId)
        ? SignedInForSubjectRightsOnly(personId)
        : Data(new
        {
            token = SignToken(ClaimsOf(personId)),
            expiresAt = DateTimeOffset.UtcNow.AddHours(1),
            emailVerified = false,
            requiresTwoFactor = false,
            challengeToken = (string?)null,
            availableMethods = Array.Empty<string>(),
            processingRestricted = false
        });

    /// <summary>
    ///     Heimdall's answer to a restricted identity: a token of the subject-rights audience claiming no scope, with a
    ///     security stamp for a person and none for a Google User, as Heimdall issues it.
    /// </summary>
    private IResult SignedInForSubjectRightsOnly(Guid personId)
    {
        var claims = new Dictionary<string, string>
        {
            ["id"] = personId.ToString(),
            ["role"] = "3",
            ["subjectRightsOnly"] = "true"
        };

        if (!_googleUserIds.ContainsKey(personId))
        {
            claims["sst"] = Guid.NewGuid().ToString();
        }

        return Data(new
        {
            token = SignToken(claims, SubjectRightsAudience),
            expiresAt = DateTimeOffset.UtcNow.AddHours(1),
            emailVerified = true,
            requiresTwoFactor = false,
            challengeToken = (string?)null,
            availableMethods = Array.Empty<string>(),
            processingRestricted = true
        }, StatusCodes.Status200OK, SubjectRightsOnlySignInMessage);
    }

    private sealed record GoogleClaims(string Subject, string Email, bool EmailVerified, string? Nonce, string? Name);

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

/// <summary>Which administrator <see cref="FakeHeimdall.AddAdmin" /> registers.</summary>
public enum AdminKind
{
    /// <summary>A Scope Admin owning Mosaic's scope: the server's owner.</summary>
    Owner,

    /// <summary>A Scope Admin owning another scope.</summary>
    OtherScope,

    /// <summary>A System Admin, who owns no scope.</summary>
    System
}
