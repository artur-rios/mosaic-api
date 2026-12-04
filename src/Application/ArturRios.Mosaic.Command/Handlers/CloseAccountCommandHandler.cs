using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Command.Validators;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Mosaic.Shared.Storage;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     Closes the calling device's account (UC-08 steps 3–4, FR-AC-15): verifies a fresh re-authentication through
///     Heimdall and that it names the account's own identity, cancels the account's Paddle subscription, deletes every
///     record of the account in one database operation, then erases its stored contents and closes its devices' live
///     connections. The Heimdall identity is not deleted.
/// </summary>
/// <remarks>
///     <para>
///         The re-authentication is a Heimdall sign-in like UC-02's and UC-03's, relayed by the same client: the password
///         under the email the account keeps (UC-07), answered by a two-factor challenge that comes back to this same
///         endpoint with its code (no state is kept between the two); or a Google ID token with its nonce. The token
///         Heimdall answers with is read as a sign-in's is, and must name the identity the account belongs to: another
///         identity, a Google account Heimdall does not know, or a token of someone outside the scope, is refused
///         (AF-01), and nothing is deleted.
///     </para>
///     <para>
///         Only the account's full devices may close it (System Requirements Document §7): an agent device is refused
///         before Heimdall is asked. Heimdall unavailable or answering outside its contract is AF-03's 503 (FR-AC-17),
///         and so is a subscription that cannot be cancelled now: in both cases nothing is deleted. A failed
///         re-authentication is a 403, never a 401, which would read as the device's own session having ended.
///     </para>
///     <para>
///         The records go in one operation: the account's row, whose foreign keys cascade to every table that belongs
///         to it (its devices and their sessions today; its items, revisions, envelopes, content keys, pairings and
///         subscription as they arrive). Every other device of the account is refused on its next request, its session
///         being gone (step 5). The stored contents and the live connections come after, and their failures are logged
///         without undoing the closure.
///     </para>
///     <para>
///         Re-authentications are counted per account (NFR-08), so a stolen access token cannot be used to guess the
///         password through this endpoint. Nothing secret or personal is logged (NFR-10).
///     </para>
/// </remarks>
public class CloseAccountCommandHandler(
    IAsyncRepository<Account, long> accounts,
    IHeimdallClient heimdall,
    IHeimdallTokenReader heimdallTokens,
    ISubscriptionCanceller subscriptions,
    IAccountContentEraser contents,
    ILiveConnections liveConnections,
    ITargetRateLimiter limiter,
    ILogger<CloseAccountCommandHandler> logger)
    : ICommandHandlerAsync<CloseAccountCommand, CloseAccountCommandOutput>
{
    /// <summary>The rate limiter's scope for closures' re-authentications, counted per account (NFR-08).</summary>
    public const string RateLimitScope = "account-closure";

    private static readonly CloseAccountCommandValidator s_validator = new();

    public async Task<DataOutput<CloseAccountCommandOutput?>> HandleAsync(CloseAccountCommand command,
        CancellationToken cancellationToken = default)
    {
        if (command.DeviceKind != DeviceKind.Full)
        {
            MosaicMetrics.AgentDeviceRefused("account-closure");

            return Failure(AccountMessages.AgentDeviceCannotClose);
        }

        var validation = await s_validator.ValidateAsync(command, cancellationToken);

        if (!validation.IsValid)
        {
            return Failure([.. validation.Errors.Select(error => error.ErrorMessage).Distinct()]);
        }

        var account = await accounts.Query().FirstOrDefaultAsync(x => x.PublicId == command.AccountId, cancellationToken);

        if (account is null)
        {
            return Failure(AccountMessages.AccountNotFound);
        }

        if (!limiter.TryAcquire(RateLimitScope, account.PublicId.ToString()))
        {
            return RateLimitedOutput.Refuse<CloseAccountCommandOutput?>(IdentityMessages.TooManyAttempts,
                limiter.Window);
        }

        var reauthentication = await ReauthenticateAsync(command, account, cancellationToken);

        if (reauthentication is not null)
        {
            return reauthentication;
        }

        return await CloseAsync(account);
    }

    /// <summary>
    ///     Steps 2–3: the re-authentication, relayed to Heimdall. <see langword="null" /> when it names the account's own
    ///     identity; otherwise the answer to give, a challenge to answer included.
    /// </summary>
    private async Task<DataOutput<CloseAccountCommandOutput?>?> ReauthenticateAsync(CloseAccountCommand command,
        Account account, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(command.Password))
        {
            return await ReauthenticateWithPasswordAsync(command.Password, account, cancellationToken);
        }

        if (!string.IsNullOrWhiteSpace(command.ChallengeToken))
        {
            return await ReauthenticateWithCodeAsync(command, account, cancellationToken);
        }

        return await ReauthenticateWithGoogleAsync(command.IdToken!.Trim(), command.Nonce, account, cancellationToken);
    }

    private async Task<DataOutput<CloseAccountCommandOutput?>?> ReauthenticateWithPasswordAsync(string password,
        Account account, CancellationToken cancellationToken)
    {
        // The account keeps the email Heimdall held at its last sign-in (UC-07); without one, there is nothing to sign
        // in with until the next sign-in copies it.
        if (account.Email is not { Length: > 0 } email)
        {
            return Failure(AccountMessages.CloseEmailUnknown);
        }

        var result = await heimdall.SignInAsync(email, password, cancellationToken);

        if (!result.Answered)
        {
            return Unavailable("Heimdall failed ({Failure})", result.Failure);
        }

        return result.StatusCode switch
        {
            200 when result.Body?.Data is { RequiresTwoFactor: true } challenge => Challenge(challenge),
            200 when result.Body?.Data is { } answer => await VerifyIdentityAsync(answer, account, cancellationToken),
            401 => Failure(AccountMessages.ClosePasswordWrong),
            429 => TooManyAttempts(result.RetryAfter),
            _ => Unavailable("Heimdall answered {StatusCode} outside its contract", result.StatusCode)
        };
    }

    private async Task<DataOutput<CloseAccountCommandOutput?>?> ReauthenticateWithCodeAsync(
        CloseAccountCommand command, Account account, CancellationToken cancellationToken)
    {
        var request = new HeimdallTwoFactorRequest(command.ChallengeToken!.Trim(), Trimmed(command.Code),
            Trimmed(command.RecoveryCode));

        var result = await heimdall.VerifyTwoFactorAsync(request, cancellationToken);

        if (!result.Answered)
        {
            return Unavailable("Heimdall failed ({Failure})", result.Failure);
        }

        var errors = result.Body?.ErrorList ?? [];

        return result.StatusCode switch
        {
            200 when result.Body?.Data is { RequiresTwoFactor: false } answer =>
                await VerifyIdentityAsync(answer, account, cancellationToken),
            401 when errors.Contains(VerifyTwoFactorCommandHandler.FactorInvalid) =>
                Failure(AccountMessages.CloseCodeWrong),
            401 when errors.Contains(VerifyTwoFactorCommandHandler.ChallengeTokenInvalid)
                     || errors.Contains(VerifyTwoFactorCommandHandler.ScopeNoLongerEligible) =>
                Failure(AccountMessages.CloseChallengeExpired),
            429 => TooManyAttempts(result.RetryAfter),
            _ => Unavailable("Heimdall answered {StatusCode} outside its contract", result.StatusCode)
        };
    }

    private async Task<DataOutput<CloseAccountCommandOutput?>?> ReauthenticateWithGoogleAsync(string idToken,
        string? nonce, Account account, CancellationToken cancellationToken)
    {
        // A token whose subject cannot be read is not Google's: Heimdall is not asked.
        if (GoogleSignInCommandHandler.SubjectOf(idToken) is null)
        {
            return Failure(AccountMessages.CloseGoogleFailed);
        }

        // No invitation code: a Google account Heimdall does not know is refused rather than registered.
        var result = await heimdall.GoogleSignInAsync(new HeimdallGoogleSignInRequest(idToken, Trimmed(nonce), null),
            cancellationToken);

        if (!result.Answered)
        {
            return Unavailable("Heimdall failed ({Failure})", result.Failure);
        }

        var errors = result.Body?.ErrorList ?? [];

        return result.StatusCode switch
        {
            200 when result.Body?.Data is { RequiresTwoFactor: false } answer =>
                await VerifyIdentityAsync(answer, account, cancellationToken),
            401 => Failure(AccountMessages.CloseGoogleFailed),
            // A Google account Heimdall does not know as a Google User of the scope cannot be this account's identity.
            403 when errors.Contains(GoogleSignInCommandHandler.RegistrationByInvitationOnly)
                     || errors.Contains(GoogleSignInCommandHandler.GoogleEmailNotVerified) =>
                Failure(AccountMessages.CloseWrongIdentity),
            400 when errors.Contains(GoogleSignInCommandHandler.InvitationCodeInvalid) =>
                Failure(AccountMessages.CloseWrongIdentity),
            409 => Failure(AccountMessages.CloseWrongIdentity),
            429 => TooManyAttempts(result.RetryAfter),
            // Google sign-in turned off for the scope (403) lands here too: the User can only try later.
            _ => Unavailable("Heimdall answered {StatusCode} outside its contract", result.StatusCode)
        };
    }

    /// <summary>
    ///     Reads the token Heimdall answered the re-authentication with and checks that it names the account's identity.
    ///     <see langword="null" /> when it does.
    /// </summary>
    /// <remarks>
    ///     An identity whose processing is restricted is answered with a subject-rights-only token, which Heimdall
    ///     issues so the person can still exercise their data-protection rights; erasing their Mosaic data is one of
    ///     them, so it is read here under its own audience and accepted for this closure alone. A sign-in still
    ///     refuses it. Every other answer's token is read as a sign-in reads it, which refuses a subject-rights-only
    ///     token.
    /// </remarks>
    private async Task<DataOutput<CloseAccountCommandOutput?>?> VerifyIdentityAsync(HeimdallSignIn answer,
        Account account, CancellationToken cancellationToken)
    {
        if (answer.Token is not { Length: > 0 } token)
        {
            return Unavailable("Heimdall answered without a token");
        }

        var reading = answer.ProcessingRestricted
            ? await heimdallTokens.ReadSubjectRightsAsync(token, cancellationToken)
            : await heimdallTokens.ReadAsync(token, cancellationToken);

        switch (reading.Trust)
        {
            case HeimdallTokenTrust.Untrusted:
                return Unavailable("Heimdall's token could not be trusted");
            case HeimdallTokenTrust.Trusted when reading.Identity!.IdentityId == account.HeimdallIdentityId:
                return null;
            default:
                logger.LogWarning("Refused an account closure: the re-authentication named another identity");

                return Failure(AccountMessages.CloseWrongIdentity);
        }
    }

    /// <summary>
    ///     Step 4: the subscription first, and nothing deleted unless it is cancelled; then every record in one
    ///     operation; then the stored contents and the live connections.
    /// </summary>
    private async Task<DataOutput<CloseAccountCommandOutput?>> CloseAsync(Account account)
    {
        var accountId = account.PublicId;

        if (!await CancelSubscriptionAsync(accountId))
        {
            return Unavailable("the account's subscription could not be cancelled");
        }

        var deleted = await accounts.DeleteAsync(account, CancellationToken.None);

        if (!deleted.Success)
        {
            // Another closure of the same account won the race: the account is gone all the same.
            if (!deleted.Errors.Contains(RelationalErrors.ConcurrencyMessage))
            {
                logger.LogError("Could not delete an account's records at its closure: {Errors}", deleted.Errors);

                return Failure(AccountMessages.CloseUnavailable);
            }

            logger.LogInformation("An account was closed by another of its devices meanwhile");
        }

        await AfterDeletionAsync("erase the account's stored contents",
            () => contents.EraseAsync(accountId, CancellationToken.None));
        await AfterDeletionAsync("close the account's live connections",
            () => liveConnections.CloseAccountAsync(accountId, CancellationToken.None));

        logger.LogInformation("Closed an account: its records are deleted");

        return DataOutput<CloseAccountCommandOutput?>.New
            .WithData(new CloseAccountCommandOutput { Closed = true })
            .WithMessage(AccountMessages.AccountClosed);
    }

    /// <summary>Whether the subscription is cancelled or there was none; a failure, thrown or answered, is logged by its kind.</summary>
    private async Task<bool> CancelSubscriptionAsync(Guid accountId)
    {
        try
        {
            return await subscriptions.CancelAsync(accountId, CancellationToken.None);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            logger.LogWarning("Cancelling an account's subscription failed ({Failure})", exception.GetType().Name);

            return false;
        }
    }

    /// <summary>
    ///     Runs a step after the records are gone, which cannot undo the closure: its failure is logged by its type
    ///     only, since an exception's message may quote what was sent.
    /// </summary>
    private async Task AfterDeletionAsync(string step, Func<Task> run)
    {
        try
        {
            await run();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
#pragma warning disable CA2254 // The steps are fixed text, chosen in this class.
            logger.LogWarning("Closed an account, but could not " + step + " ({Failure})", exception.GetType().Name);
#pragma warning restore CA2254
        }
    }

    private DataOutput<CloseAccountCommandOutput?> Challenge(HeimdallSignIn challenge)
    {
        if (challenge.ChallengeToken is not { Length: > 0 } token)
        {
            return Unavailable("Heimdall asked for a second factor without a challenge");
        }

        return DataOutput<CloseAccountCommandOutput?>.New
            .WithData(new CloseAccountCommandOutput
            {
                RequiresTwoFactor = true,
                ChallengeToken = token,
                TwoFactorMethods =
                [
                    .. SignInCommandHandler.KnownMethods.Where(method =>
                        challenge.AvailableMethods?.Contains(method) == true)
                ]
            })
            .WithMessage(AccountMessages.CloseTwoFactorRequired);
    }

    /// <summary>AF-03's 503, logged with <paramref name="reason" />: fixed text with placeholders, never a value typed.</summary>
    private DataOutput<CloseAccountCommandOutput?> Unavailable(string reason, params object?[] values)
    {
#pragma warning disable CA2254 // The reasons are fixed text, chosen in this class.
        logger.LogWarning("An account closure could not be completed, and nothing was deleted: " + reason, values);
#pragma warning restore CA2254

        return Failure(AccountMessages.CloseUnavailable);
    }

    private static DataOutput<CloseAccountCommandOutput?> TooManyAttempts(TimeSpan? retryAfter) =>
        RateLimitedOutput.Refuse<CloseAccountCommandOutput?>(IdentityMessages.TooManyAttempts, retryAfter);

    private static DataOutput<CloseAccountCommandOutput?> Failure(params string[] errors) =>
        DataOutput<CloseAccountCommandOutput?>.New.WithErrors(errors);

    private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
