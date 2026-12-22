using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Command.Sessions;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Output;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     What a sign-in (UC-02) and its challenge's answer (AF-01) share: turning Heimdall's token into a signed-in
///     device, and Mosaic's answers for what can go wrong on the way. Heimdall's text never reaches the app
///     (FR-AC-17), and nothing the Visitor typed, no token and no key is logged (NFR-10): the log says what failed, in a
///     fixed vocabulary, with Heimdall's status.
/// </summary>
public abstract class SignInHandler(DeviceSignIn deviceSignIn, ILogger logger)
{
    /// <summary>
    ///     Signs the device in with the full token Heimdall answered with. A restricted identity's token is
    ///     subject-rights-only, which no sign-in accepts: sign-in is unavailable to it (AF-06). A token of someone
    ///     who is not a User of Mosaic's scope is answered with <paramref name="outsideScope" />, wrong credentials by
    ///     default. <paramref name="kind" /> says which kind of identity signed in, for reading its name and email;
    ///     <paramref name="owner" /> whether it is the owner's sign-in, which accepts a Scope Admin of Mosaic's scope only.
    /// </summary>
    protected async Task<DataOutput<SignInCommandOutput?>> CompleteAsync(HeimdallSignIn answer,
        RegisterDeviceInput device, CancellationToken cancellationToken,
        string outsideScope = IdentityMessages.CredentialsWrong, HeimdallIdentityKind kind = HeimdallIdentityKind.Person,
        bool owner = false)
    {
        if (answer.ProcessingRestricted)
        {
            return Unavailable("the identity's processing is restricted");
        }

        if (answer.Token is not { Length: > 0 } token)
        {
            return Unavailable("Heimdall answered without a token");
        }

        var result = await deviceSignIn.SignInUserAsync(token, device, cancellationToken, kind, owner);

        return result.Outcome switch
        {
            DeviceSignInOutcome.SignedIn => SignedIn(result.Device!),
            DeviceSignInOutcome.OutsideScope => Failure(outsideScope),
            DeviceSignInOutcome.Untrusted => Unavailable("Heimdall's token could not be trusted"),
            _ => Failure(IdentityMessages.SignInUnavailable)
        };
    }

    private static DataOutput<SignInCommandOutput?> SignedIn(SignedInDevice device) =>
        DataOutput<SignInCommandOutput?>.New
            .WithData(new SignInCommandOutput
            {
                AccountId = device.AccountId,
                DeviceId = device.DeviceId,
                AccessToken = device.Access.Token,
                AccessTokenExpiresAt = device.Access.ExpiresAt,
                RenewalToken = device.Renewal.Token,
                RenewalTokenExpiresAt = device.Renewal.ExpiresAt,
                HasVault = device.HasVault
            })
            .WithMessage(IdentityMessages.SignedIn);

    /// <summary>A 429 asking the caller to wait <paramref name="retryAfter" />, or the default wait.</summary>
    protected static DataOutput<T?> TooManyAttempts<T>(TimeSpan? retryAfter) =>
        RateLimitedOutput.Refuse<T?>(IdentityMessages.TooManyAttempts, retryAfter);

    /// <summary>AF-06's 503, logged with <paramref name="reason" />: fixed text with placeholders, never a value typed.</summary>
    protected DataOutput<SignInCommandOutput?> Unavailable(string reason, params object?[] values) =>
        Unavailable<SignInCommandOutput>(reason, values);

    /// <inheritdoc cref="Unavailable(string, object?[])" />
    protected DataOutput<T?> Unavailable<T>(string reason, params object?[] values)
    {
#pragma warning disable CA2254 // The reasons are fixed text, chosen in the handlers.
        logger.LogWarning("A sign-in could not be completed: " + reason, values);
#pragma warning restore CA2254

        return DataOutput<T?>.New.WithError(IdentityMessages.SignInUnavailable);
    }

    protected static DataOutput<SignInCommandOutput?> Failure(params IEnumerable<string> errors) =>
        DataOutput<SignInCommandOutput?>.New.WithErrors(errors);
}
