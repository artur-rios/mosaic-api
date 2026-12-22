using System.Net.Http.Json;
using System.Text.Json;
using ArturRios.Mosaic.Infrastructure.Http;
using ArturRios.Mosaic.Shared.Health;
using ArturRios.Mosaic.Shared.Identity;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Infrastructure.Heimdall;

/// <summary>
///     <see cref="IHeimdallClient" /> over the <see cref="HttpClient" /> its registration configures: Heimdall's
///     address, <see cref="HeimdallOptions.Timeout" />, no redirects followed and no request logging
///     (<c>AddInfrastructure</c>).
/// </summary>
/// <remarks>
///     <para>
///         <b>Fails closed.</b> Whatever goes wrong — Heimdall unreachable, slow, answering with a server error,
///         a redirect, a body over <see cref="HeimdallOptions.MaximumResponseBytes" /> or one that is not the
///         JSON expected — the call ends in a <see cref="HeimdallFailure" />, never in an exception or a guess.
///     </para>
///     <para>
///         <b>Never logs a body</b>, the request's or the answer's (NFR-10): they carry passwords, codes and
///         tokens. A failure is logged at Warning with the operation and the HTTP status alone.
///     </para>
/// </remarks>
public sealed class HeimdallClient(HttpClient http, HeimdallOptions options, ILogger<HeimdallClient> logger)
    : IHeimdallClient
{
    /// <summary>Heimdall's readiness probe: 200 when its database answers, 503 when it does not.</summary>
    public const string ReadinessPath = "healthcheck/ready";

    public const string InvitationCheckPath = "api/auth/invitations/check";
    public const string RegisterPath = "api/auth/register";
    public const string SignInPath = "api/auth/login";
    public const string VerifyTwoFactorPath = "api/auth/2fa/verify";
    public const string ResendTwoFactorCodePath = "api/auth/2fa/challenge/resend";
    public const string GoogleSignInPath = "api/auth/google";
    public const string PasswordRecoveryPath = "api/auth/password-recovery";
    public const string PasswordResetPath = "api/auth/password-reset";

    /// <summary>A person's own record: <c>api/persons/{id}</c>.</summary>
    public const string PersonPath = "api/persons/";

    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web);

    public async Task<string> CheckReadinessAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.GetAsync(ReadinessPath, HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);

            var code = (int)response.StatusCode;

            if (code is >= 200 and < 300)
            {
                return HealthStatuses.Healthy;
            }

            logger.LogWarning("Heimdall's readiness probe answered {StatusCode}", code);

            // Heimdall answers but cannot work: up, without its database.
            return code == 503 ? HealthStatuses.Degraded : HealthStatuses.Unhealthy;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning("Heimdall's readiness probe failed: {Reason}", exception.GetType().Name);

            return HealthStatuses.Unhealthy;
        }
    }

    public Task<HeimdallResult<HeimdallAnswer<HeimdallInvitationCheck>>> CheckInvitationAsync(string code,
        CancellationToken cancellationToken) =>
        SendAsync<HeimdallAnswer<HeimdallInvitationCheck>>(HttpMethod.Post, InvitationCheckPath,
            new { code, scopeId = options.ScopeId }, "invitation check", cancellationToken);

    public Task<HeimdallResult<HeimdallAnswer<HeimdallRegistration>>> RegisterAsync(
        HeimdallRegistrationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return SendAsync<HeimdallAnswer<HeimdallRegistration>>(HttpMethod.Post, RegisterPath,
            new
            {
                name = request.Name,
                email = request.Email,
                password = request.Password,
                scopeId = options.ScopeId,
                invitationCode = request.InvitationCode
            }, "registration", cancellationToken);
    }

    public Task<HeimdallResult<HeimdallAnswer<HeimdallSignIn>>> SignInAsync(string email, string password,
        CancellationToken cancellationToken) =>
        SendAsync<HeimdallAnswer<HeimdallSignIn>>(HttpMethod.Post, SignInPath,
            new { email, password, scopeId = options.ScopeId }, "sign-in", cancellationToken);

    public Task<HeimdallResult<HeimdallAnswer<HeimdallSignIn>>> SignInAdminAsync(string email, string password,
        CancellationToken cancellationToken) =>
        SendAsync<HeimdallAnswer<HeimdallSignIn>>(HttpMethod.Post, SignInPath, new { email, password },
            "administrator sign-in", cancellationToken);

    public Task<HeimdallResult<HeimdallAnswer<HeimdallSignIn>>> VerifyTwoFactorAsync(HeimdallTwoFactorRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return SendAsync<HeimdallAnswer<HeimdallSignIn>>(HttpMethod.Post, VerifyTwoFactorPath,
            new { challengeToken = request.ChallengeToken, code = request.Code, recoveryCode = request.RecoveryCode },
            "two-factor verification", cancellationToken);
    }

    public Task<HeimdallResult<HeimdallAnswer<HeimdallSignIn>>> GoogleSignInAsync(HeimdallGoogleSignInRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return SendAsync<HeimdallAnswer<HeimdallSignIn>>(HttpMethod.Post, GoogleSignInPath,
            new
            {
                scopeId = options.ScopeId,
                idToken = request.IdToken,
                nonce = request.Nonce,
                invitationCode = request.InvitationCode
            }, "Google sign-in", cancellationToken);
    }

    public Task<HeimdallResult<HeimdallAnswer<object>>> ResendTwoFactorCodeAsync(string challengeToken,
        CancellationToken cancellationToken) =>
        SendAsync<HeimdallAnswer<object>>(HttpMethod.Post, ResendTwoFactorCodePath, new { challengeToken },
            "two-factor code resend", cancellationToken);

    public Task<HeimdallResult<HeimdallAnswer<object>>> RequestPasswordResetAsync(string email,
        CancellationToken cancellationToken) =>
        SendAsync<HeimdallAnswer<object>>(HttpMethod.Post, PasswordRecoveryPath, new { email, scopeId = options.ScopeId },
            "password recovery", cancellationToken);

    public Task<HeimdallResult<HeimdallAnswer<object>>> RequestOwnerPasswordResetAsync(string email,
        CancellationToken cancellationToken) =>
        SendAsync<HeimdallAnswer<object>>(HttpMethod.Post, PasswordRecoveryPath,
            new { email, scopeId = options.ScopeId, scopeAdmin = true }, "owner password recovery", cancellationToken);

    public Task<HeimdallResult<HeimdallAnswer<object>>> ResetPasswordAsync(string token, string newPassword,
        CancellationToken cancellationToken) =>
        SendAsync<HeimdallAnswer<object>>(HttpMethod.Post, PasswordResetPath, new { token, newPassword },
            "password reset", cancellationToken);

    public Task<HeimdallResult<HeimdallAnswer<HeimdallProfile>>> ReadOwnProfileAsync(string token,
        HeimdallIdentityKind kind, Guid identityId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);

        var path = kind == HeimdallIdentityKind.GoogleUser
            ? $"api/scopes/{options.ScopeId}/google-users/{identityId}"
            : PersonPath + identityId;

        return SendAsync<HeimdallAnswer<HeimdallProfile>>(HttpMethod.Get, path, null, "profile read", cancellationToken,
            bearerToken: token);
    }

    /// <summary>
    ///     Sends one request to Heimdall and reads its answer, for the calls the identity use cases add.
    /// </summary>
    /// <param name="method">The HTTP method.</param>
    /// <param name="path">The path, relative to Heimdall's address, such as <c>api/auth/login</c>.</param>
    /// <param name="payload">The JSON body, or <see langword="null" /> for none. Never logged.</param>
    /// <param name="operation">What the call is, for the log: a fixed name, never a value.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <param name="bearerToken">An identity's token to call with, for the calls made as that identity. Never logged.</param>
    /// <returns>
    ///     Heimdall's status and body for a 2xx or 4xx answer, which Heimdall's contract defines; a
    ///     <see cref="HeimdallFailure" /> for anything else.
    /// </returns>
    public async Task<HeimdallResult<TResponse>> SendAsync<TResponse>(
        HttpMethod method, string path, object? payload, string operation, CancellationToken cancellationToken,
        string? bearerToken = null)
    {
        using var request = new HttpRequestMessage(method, path);

        if (bearerToken is not null)
        {
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearerToken);
        }

        if (payload is not null)
        {
            request.Content = JsonContent.Create(payload, options: s_json);
        }

        HttpResponseMessage response;

        try
        {
            response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return Fail<TResponse>(operation, HeimdallFailure.Unavailable, exception.GetType().Name);
        }

        using (response)
        {
            var code = (int)response.StatusCode;
            var retryAfter = RetryAfterOf(response);

            if (code >= 500)
            {
                return Fail<TResponse>(operation, HeimdallFailure.Unavailable, $"HTTP {code}");
            }

            if (code is < 200 or >= 300 and < 400)
            {
                return Fail<TResponse>(operation, HeimdallFailure.UnexpectedResponse, $"HTTP {code}");
            }

            byte[]? body;

            try
            {
                body = await BoundedContent.ReadAsync(response.Content, HeimdallOptions.MaximumResponseBytes,
                    cancellationToken);
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException
                                                  or TaskCanceledException)
            {
                return Fail<TResponse>(operation, HeimdallFailure.Unavailable, exception.GetType().Name);
            }

            if (body is null)
            {
                return Fail<TResponse>(operation, HeimdallFailure.UnexpectedResponse, "oversized body");
            }

            if (body.Length == 0)
            {
                return HeimdallResult<TResponse>.Answer(code, default, retryAfter);
            }

            try
            {
                return HeimdallResult<TResponse>.Answer(code, JsonSerializer.Deserialize<TResponse>(body, s_json),
                    retryAfter);
            }
            catch (JsonException)
            {
                return Fail<TResponse>(operation, HeimdallFailure.UnexpectedResponse, "unreadable body");
            }
        }
    }

    /// <summary>How long Heimdall asked to wait, as a delay or as a date; nothing when it did not say.</summary>
    private static TimeSpan? RetryAfterOf(HttpResponseMessage response) => response.Headers.RetryAfter switch
    {
        { Delta: { } delta } => delta,
        { Date: { } date } => date - DateTimeOffset.UtcNow is var wait && wait > TimeSpan.Zero ? wait : TimeSpan.Zero,
        _ => null
    };

    private HeimdallResult<T> Fail<T>(string operation, HeimdallFailure failure, string reason)
    {
        logger.LogWarning("Heimdall {Operation} failed ({Failure}): {Reason}", operation, failure, reason);

        return HeimdallResult<T>.Failed(failure);
    }
}
