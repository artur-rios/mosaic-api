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
///     Nothing secret is logged (NFR-10): the log names the device's platform and client, never the identity, a token
///     or a key.
/// </remarks>
public class DeviceSignIn(
    IHeimdallTokenReader heimdallTokens,
    IAsyncRepository<Account, long> accounts,
    IAsyncRepository<Device, long> devices,
    IRenewalTokenIssuer renewalTokens,
    IAccessTokenIssuer accessTokens,
    TimeProvider clock,
    ILogger<DeviceSignIn> logger)
{
    /// <summary>
    ///     Signs the device in for the identity a Heimdall sign-in token speaks for, when it is a User of Mosaic's
    ///     scope. A Scope Admin's token is outside UC-02, which signs in Users only: the Owner's sign-in is UC-77's.
    /// </summary>
    /// <param name="heimdallToken">The full token Heimdall answered the sign-in with. Never logged.</param>
    /// <param name="input">The device signing in, already validated.</param>
    /// <param name="cancellationToken">Cancels the token's reading; the writes are not cancelled halfway.</param>
    public async Task<DeviceSignInResult> SignInUserAsync(string heimdallToken, RegisterDeviceInput input,
        CancellationToken cancellationToken)
    {
        var reading = await heimdallTokens.ReadAsync(heimdallToken, cancellationToken);

        switch (reading.Trust)
        {
            case HeimdallTokenTrust.Untrusted:
                return new DeviceSignInResult(DeviceSignInOutcome.Untrusted);
            case HeimdallTokenTrust.Trusted when reading.Identity!.Role == HeimdallRole.User:
                var device = await SignInAsync(reading.Identity.IdentityId, input, cancellationToken);

                return device is null
                    ? new DeviceSignInResult(DeviceSignInOutcome.NotSaved)
                    : new DeviceSignInResult(DeviceSignInOutcome.SignedIn, device);
            default:
                return new DeviceSignInResult(DeviceSignInOutcome.OutsideScope);
        }
    }

    /// <summary>
    ///     Signs the device in for the Heimdall identity <paramref name="identityId" />, opening its account first if
    ///     it has none. <see langword="null" /> when the account or the device could not be saved, which is logged.
    /// </summary>
    public async Task<SignedInDevice?> SignInAsync(Guid identityId, RegisterDeviceInput input,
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

        var opened = account is null;
        Device device;
        ArturRios.Output.DataOutput<long> saved;

        if (account is null)
        {
            account = Account.Open(identityId, now);
            device = account.SignInDevice(registration, grant, now);
            saved = await accounts.CreateAsync(account, CancellationToken.None);
        }
        else
        {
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

        // UC-09 stores the vault's envelopes; until then no account has a vault, and every device goes on to create it.
        return new SignedInDevice(account.PublicId, device.PublicId, access, renewal, HasVault: false);
    }
}
