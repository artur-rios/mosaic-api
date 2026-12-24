using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Validators;
using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Mosaic.Shared.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Sessions;

/// <summary>A device signed in: its account, itself, its device session's tokens, and whether the account has a vault.</summary>
public sealed record SignedInDevice(Guid AccountId, Guid DeviceId, AccessToken Access, RenewalToken Renewal, bool HasVault);

/// <summary>How a sign-in through a Heimdall token ended.</summary>
public enum DeviceSignInOutcome
{
    /// <summary>The device is signed in.</summary>
    SignedIn,

    /// <summary>The token is not one Heimdall issued as its contract says: answered as Heimdall failing (FR-AC-17).</summary>
    Untrusted,

    /// <summary>A genuine token of someone who is not a User of Mosaic's scope: answered as wrong credentials (AF-04).</summary>
    OutsideScope,

    /// <summary>The account or the device could not be saved.</summary>
    NotSaved
}

/// <summary>What <see cref="DeviceSignIn.SignInUserAsync" /> did: its outcome, and the device when it signed in.</summary>
public sealed record DeviceSignInResult(DeviceSignInOutcome Outcome, SignedInDevice? Device = null);

/// <summary>
///     The step every sign-in ends with, once Heimdall has authenticated the identity (UC-01 step 5, UC-02 step 3):
///     creates the Mosaic account the first time the identity signs in (FR-AC-08), registers the device as a full
///     device with its name, platform and public keys, and opens its device session (FR-AC-09).
/// </summary>
/// <remarks>
///     <para>
///         Each sign-in also copies the identity's name and email from Heimdall to the account (UC-07, FR-AC-14), reading
///         the identity's own record with the token just received, since Mosaic keeps no Heimdall token to read it later.
///         That read never holds the sign-in back beyond the Heimdall client's timeout, nor fails it: when it cannot be
///         made, the account keeps the name and email it had, none for a new one, and the failure's kind is logged.
///     </para>
///     <para>
///         It answers whether the account has a vault: whether its envelopes exist (UC-09), so the device goes on to
///         unlock the vault (UC-10) rather than create one. A new account has none.
///     </para>
///     <para>
///         Nothing secret or personal is logged (NFR-10): the log names the device's platform and client, never the
///         identity, its name or email, a token or a key.
///     </para>
/// </remarks>
public class DeviceSignIn(
    IHeimdallTokenReader heimdallTokens,
    IHeimdallClient heimdall,
    IAsyncRepository<Account, long> accounts,
    IAsyncRepository<Device, long> devices,
    IAsyncReadOnlyRepository<VaultEnvelope, long> envelopes,
    IRenewalTokenIssuer renewalTokens,
    IAccessTokenIssuer accessTokens,
    TimeProvider clock,
    ILogger<DeviceSignIn> logger)
{
    /// <summary>
    ///     Signs the device in for the identity a Heimdall sign-in token speaks for, when it is a User of Mosaic's
    ///     scope; or, on the owner's sign-in (<paramref name="owner" />), a Scope Admin of Mosaic's scope, the server's
    ///     owner, whose account is an ordinary one. Each path accepts only its own kind: a Scope Admin's token on a
    ///     User's sign-in, or a User's on the owner's, is outside it, and the latter is logged by its kind alone.
    /// </summary>
    /// <param name="heimdallToken">The full token Heimdall answered the sign-in with. Never logged.</param>
    /// <param name="input">The device signing in, already validated.</param>
    /// <param name="cancellationToken">Cancels the token's reading; the writes are not cancelled halfway.</param>
    /// <param name="kind">Which kind of identity signed in: a person, or a Google User through Google.</param>
    /// <param name="owner">Whether this is the owner's sign-in, which accepts a Scope Admin of Mosaic's scope only.</param>
    public async Task<DeviceSignInResult> SignInUserAsync(string heimdallToken, RegisterDeviceInput input,
        CancellationToken cancellationToken, HeimdallIdentityKind kind = HeimdallIdentityKind.Person,
        bool owner = false)
    {
        var expected = owner ? HeimdallRole.ScopeAdmin : HeimdallRole.User;

        var reading = await heimdallTokens.ReadAsync(heimdallToken, cancellationToken);

        switch (reading.Trust)
        {
            case HeimdallTokenTrust.Untrusted:
                return new DeviceSignInResult(DeviceSignInOutcome.Untrusted);
            case HeimdallTokenTrust.Trusted when reading.Identity!.Role == expected:
                var profile = await ReadProfileAsync(heimdallToken, kind, reading.Identity.IdentityId,
                    cancellationToken);
                var device = await SignInAsync(reading.Identity.IdentityId, input, cancellationToken, profile);

                return device is null
                    ? new DeviceSignInResult(DeviceSignInOutcome.NotSaved)
                    : new DeviceSignInResult(DeviceSignInOutcome.SignedIn, device);
            default:
                if (owner)
                {
                    // Its kind only, so a misconfigured scope can be diagnosed; never whose it was (NFR-10).
                    logger.LogWarning(
                        "Refused a sign-in: an owner sign-in answered a token that is not a Scope Admin of Mosaic's scope ({Kind})",
                        reading.Trust == HeimdallTokenTrust.Trusted ? reading.Identity!.Role.ToString() : "another scope");
                }

                return new DeviceSignInResult(DeviceSignInOutcome.OutsideScope);
        }
    }

    /// <summary>
    ///     The name and email Heimdall holds for the identity, read from its own record with
    ///     <paramref name="heimdallToken" />; <see langword="null" /> when they cannot be read, which is logged by its kind
    ///     alone.
    /// </summary>
    public async Task<HeimdallProfile?> ReadProfileAsync(string heimdallToken, HeimdallIdentityKind kind,
        Guid identityId, CancellationToken cancellationToken)
    {
        var read = await heimdall.ReadOwnProfileAsync(heimdallToken, kind, identityId, cancellationToken);

        if (read is not { Answered: true, StatusCode: 200, Body.Data: { } profile })
        {
            logger.LogWarning(
                "Could not read the identity's name and email from Heimdall ({Failure}, HTTP {StatusCode}); the account keeps the ones it had",
                read.Failure, read.StatusCode);

            return null;
        }

        if (profile.Name?.Trim().Length > Account.MaximumNameLength
            || profile.Email?.Trim().Length > Account.MaximumEmailLength)
        {
            logger.LogWarning(
                "Heimdall's name and email for the identity are longer than an account keeps; the account keeps the ones it had");

            return null;
        }

        return profile;
    }

    /// <summary>
    ///     Signs the device in for the Heimdall identity <paramref name="identityId" />, opening its account first if
    ///     it has none. <see langword="null" /> when the account or the device could not be saved, which is logged.
    /// </summary>
    /// <param name="identityId">The identity Heimdall signed in.</param>
    /// <param name="input">The device signing in, already validated.</param>
    /// <param name="cancellationToken">Cancels the account's lookup; the writes are not cancelled halfway.</param>
    /// <param name="profile">
    ///     The identity's name and email as Heimdall holds them now, which replace the account's; <see langword="null" />
    ///     keeps the ones it has.
    /// </param>
    public async Task<SignedInDevice?> SignInAsync(Guid identityId, RegisterDeviceInput input,
        CancellationToken cancellationToken, HeimdallProfile? profile = null)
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

        var opened = account is null;
        Device device;
        ArturRios.Output.DataOutput<long> saved;

        account ??= Account.Open(identityId, now);

        if (profile is not null)
        {
            account.RefreshIdentity(profile.Name, profile.Email, profile.EmailVerified);
        }

        // A new account has no vault; an existing one has once a device stored its envelopes (UC-09), and still has one
        // the server deleted after its subscription ended (UC-76): the device joins it, never creates another.
        var hasVault = !opened && (account.VaultDeletedAt is not null ||
                                   await envelopes.Query().AnyAsync(x => x.AccountId == account.Id, cancellationToken));

        if (opened)
        {
            device = account.SignInDevice(registration, grant, now);
            saved = await accounts.CreateAsync(account, CancellationToken.None);
        }
        else
        {
            // The account was read tracked, so saving the device saves its refreshed name and email with it.
            device = account.SignInDevice(registration, grant, now);
            saved = await devices.CreateAsync(device, CancellationToken.None);
        }

        if (!saved.Success)
        {
            logger.LogError("Could not save a signed-in device or its account: {Errors}", saved.Errors);

            return null;
        }

        var access = accessTokens.Issue(new DeviceSessionIdentity(account.PublicId, device.PublicId, device.Kind));

        logger.LogInformation("Signed in a {Platform} {Client} device to {Which} account", platform, client,
            opened ? "a new" : "an existing");

        // With a vault the device goes on to unlock it (UC-10); without one, to create it (UC-09).
        return new SignedInDevice(account.PublicId, device.PublicId, access, renewal, hasVault);
    }
}
