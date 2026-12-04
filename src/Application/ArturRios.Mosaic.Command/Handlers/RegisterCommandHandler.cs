using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Command.Validators;
using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Mosaic.Shared.Security;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     Registers a Visitor with an invitation (UC-01 steps 4–5): relays the registration to Heimdall in Mosaic's
///     scope (FR-AC-01), signs the new identity in through Heimdall and checks its token, creates the Mosaic account
///     the first time the identity signs in (FR-AC-08), and registers the device with a new device session
///     (FR-AC-09).
/// </summary>
/// <remarks>
///     <para>
///         Heimdall's answers are translated, never passed on (FR-AC-17): an unusable code is AF-01's refusal, its
///         field errors are AF-02's in Mosaic's words, an address already registered is AF-03's, too many attempts
///         are AF-05's 429 with Heimdall's wait, and anything else, Heimdall unreachable included, is AF-04's 503.
///         Nothing of Mosaic's is created before Heimdall has registered and signed the identity in.
///     </para>
///     <para>
///         If Heimdall registers the identity and the sign-in that follows fails, the identity exists in Heimdall
///         without a Mosaic account; signing in (UC-02) creates it then, as FR-AC-08 says.
///     </para>
///     <para>
///         Nothing the Visitor typed is logged, nor any token or key (NFR-10): the log says what failed, in a fixed
///         vocabulary, with Heimdall's status.
///     </para>
/// </remarks>
public class RegisterCommandHandler(
    IHeimdallClient heimdall,
    IHeimdallTokenReader heimdallTokens,
    IAsyncRepository<Account, long> accounts,
    IAsyncRepository<Device, long> devices,
    IRenewalTokenIssuer renewalTokens,
    IAccessTokenIssuer accessTokens,
    ITargetRateLimiter limiter,
    TimeProvider clock,
    ILogger<RegisterCommandHandler> logger)
    : ICommandHandlerAsync<RegisterCommand, RegisterCommandOutput>
{
    /// <summary>The rate limiter's scope for registrations, counted per address (NFR-08).</summary>
    public const string RateLimitScope = "register";

    private static readonly RegisterCommandValidator s_validator = new();

    /// <summary>Heimdall's registration messages and Mosaic's words for them.</summary>
    private static readonly Dictionary<string, string> s_fieldErrors = new(StringComparer.Ordinal)
    {
        ["Name is required."] = IdentityMessages.NameRequired,
        ["Name must be at most 200 characters."] = IdentityMessages.NameTooLong,
        ["Email is required."] = IdentityMessages.EmailRequired,
        ["Email is not valid."] = IdentityMessages.EmailInvalid,
        ["Email must be at most 256 characters."] = IdentityMessages.EmailTooLong,
        ["Password is required."] = IdentityMessages.PasswordRequired,
        ["Password must be at least 8 characters."] = IdentityMessages.PasswordTooShort
    };

    private const string InvalidCodeError = "This invitation code is not valid.";

    public async Task<DataOutput<RegisterCommandOutput?>> HandleAsync(RegisterCommand command,
        CancellationToken cancellationToken = default)
    {
        var validation = await s_validator.ValidateAsync(command, cancellationToken);

        if (!validation.IsValid)
        {
            return Failure([.. validation.Errors.Select(error => error.ErrorMessage).Distinct()]);
        }

        var name = command.Name!.Trim();
        var email = command.Email!.Trim();
        var code = command.InvitationCode!.Trim();
        var password = command.Password!;

        if (!limiter.TryAcquire(RateLimitScope, email.ToLowerInvariant()))
        {
            return RateLimitedOutput.Refuse<RegisterCommandOutput?>(IdentityMessages.TooManyAttempts, limiter.Window);
        }

        var registration = await heimdall.RegisterAsync(new HeimdallRegistrationRequest(name, email, password, code),
            cancellationToken);

        if (Refusal(registration) is { } refused)
        {
            return refused;
        }

        var signIn = await heimdall.SignInAsync(email, password, cancellationToken);

        if (signIn is { Answered: true, StatusCode: 429 })
        {
            return RateLimitedOutput.Refuse<RegisterCommandOutput?>(IdentityMessages.TooManyAttempts, signIn.RetryAfter);
        }

        if (signIn is not { Answered: true, StatusCode: 200, Body.Data: { Token: { Length: > 0 } token } answer }
            || answer.RequiresTwoFactor || answer.ProcessingRestricted)
        {
            return Unavailable("the sign-in after it answered {Failure} {StatusCode}", signIn.Failure, signIn.StatusCode);
        }

        var identity = await heimdallTokens.ReadAsync(token, cancellationToken);

        if (identity is null)
        {
            return Unavailable("Heimdall's token could not be trusted");
        }

        if (registration.Body!.Data!.PersonId is { } personId && personId != identity.IdentityId)
        {
            return Unavailable("the signed-in identity is not the one registered");
        }

        return await SignInDeviceAsync(identity.IdentityId, command.Device!, cancellationToken);
    }

    /// <summary>What to answer when Heimdall did not register the identity; <see langword="null" /> when it did.</summary>
    private DataOutput<RegisterCommandOutput?>? Refusal(HeimdallResult<HeimdallAnswer<HeimdallRegistration>> result)
    {
        if (!result.Answered)
        {
            return Unavailable("Heimdall failed ({Failure})", result.Failure);
        }

        var errors = result.Body?.ErrorList ?? [];

        switch (result.StatusCode)
        {
            case 201 when result.Body?.Data is not null:
                return null;
            case 400 when errors.Contains(InvalidCodeError):
                return Failure([IdentityMessages.InvitationUnusable]);
            case 400 when errors.Count > 0 && errors.All(s_fieldErrors.ContainsKey):
                return Failure([.. errors.Select(error => s_fieldErrors[error]).Distinct()]);
            case 409:
                return Failure([IdentityMessages.AlreadyRegistered]);
            case 429:
                return RateLimitedOutput.Refuse<RegisterCommandOutput?>(IdentityMessages.TooManyAttempts, result.RetryAfter);
            default:
                return Unavailable("Heimdall answered {StatusCode} outside its contract", result.StatusCode);
        }
    }

    private async Task<DataOutput<RegisterCommandOutput?>> SignInDeviceAsync(Guid identityId, RegisterDeviceInput input,
        CancellationToken cancellationToken)
    {
        RegisterDeviceInputValidator.TryDecodeKey(input.EncryptionPublicKey, out var encryptionKey);
        RegisterDeviceInputValidator.TryDecodeKey(input.SigningPublicKey, out var signingKey);
        RegisterDeviceInputValidator.TryParse<DevicePlatform>(input.Platform, out var platform);
        RegisterDeviceInputValidator.TryParse<DeviceClient>(input.Client, out var client);

        var now = clock.GetUtcNow();
        var renewal = renewalTokens.Issue();
        var grant = new RenewalGrant(renewal.Hash, renewal.ExpiresAt);
        var registration = new DeviceRegistration(input.Name, platform, client, DeviceKind.Full, encryptionKey, signingKey);

        var account = await accounts.Query()
            .FirstOrDefaultAsync(x => x.HeimdallIdentityId == identityId, cancellationToken);

        Device device;
        DataOutput<long> saved;

        if (account is null)
        {
            account = Account.Open(identityId, now);
            device = account.SignInDevice(registration, grant, now);
            saved = await accounts.CreateAsync(account, cancellationToken);
        }
        else
        {
            device = account.SignInDevice(registration, grant, now);
            saved = await devices.CreateAsync(device, cancellationToken);
        }

        if (!saved.Success)
        {
            logger.LogError("Could not save a registered account's device: {Errors}", saved.Errors);

            return Failure([IdentityMessages.RegistrationUnavailable]);
        }

        var access = accessTokens.Issue(new DeviceSessionIdentity(account.PublicId, device.PublicId, device.Kind));

        logger.LogInformation("Registered an account and signed in its {Platform} {Client} device", platform, client);

        return DataOutput<RegisterCommandOutput?>.New
            .WithData(new RegisterCommandOutput
            {
                AccountId = account.PublicId,
                DeviceId = device.PublicId,
                AccessToken = access.Token,
                AccessTokenExpiresAt = access.ExpiresAt,
                RenewalToken = renewal.Token,
                RenewalTokenExpiresAt = renewal.ExpiresAt
            })
            .WithMessage(IdentityMessages.Registered);
    }

    private DataOutput<RegisterCommandOutput?> Unavailable(string reason, params object?[] values)
    {
#pragma warning disable CA2254 // The reasons are fixed text, chosen in this class.
        logger.LogWarning("A registration could not be completed: " + reason, values);
#pragma warning restore CA2254

        return Failure([IdentityMessages.RegistrationUnavailable]);
    }

    private static DataOutput<RegisterCommandOutput?> Failure(IEnumerable<string> errors) =>
        DataOutput<RegisterCommandOutput?>.New.WithErrors(errors);
}
