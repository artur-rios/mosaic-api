using ArturRios.Mediator.Command;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Command.Input;

/// <summary>
///     Closing the calling device's account (UC-08 steps 2–4, FR-AC-15): <c>DELETE /api/accounts/me</c>, with a fresh
///     re-authentication through Heimdall in its body. It holds exactly one way of re-authenticating: the identity's
///     <see cref="Password" />; the answer to the two-factor challenge that password was answered with
///     (<see cref="ChallengeToken" /> and <see cref="Code" /> or <see cref="RecoveryCode" />); or a Google ID token
///     obtained for this attempt (<see cref="IdToken" /> and its <see cref="Nonce" />). None of them is ever logged
///     (NFR-10).
/// </summary>
/// <remarks>
///     The account and the device kind come from the device's access token, which the controller sets and never binds
///     from the request, so a device only ever closes its own account.
/// </remarks>
public class CloseAccountCommand : BaseCommand
{
    /// <summary>The calling device's account, from its access token.</summary>
    public Guid AccountId { get; set; }

    /// <summary>The calling device's kind, from its access token: an agent device may not close the account.</summary>
    public DeviceKind DeviceKind { get; set; } = DeviceKind.Full;

    /// <summary>The identity's password, signed in with at Heimdall under the email the account keeps.</summary>
    public string? Password { get; set; }

    /// <summary>The challenge a password re-authentication was answered with, sent back with its code.</summary>
    public string? ChallengeToken { get; set; }

    /// <summary>The code from the authenticator app or the email; or else <see cref="RecoveryCode" />.</summary>
    public string? Code { get; set; }

    /// <summary>One of the identity's recovery codes, instead of <see cref="Code" />.</summary>
    public string? RecoveryCode { get; set; }

    /// <summary>A Google ID token obtained for this attempt; Heimdall verifies it and accepts it once.</summary>
    public string? IdToken { get; set; }

    /// <summary>The nonce the app asked Google for <see cref="IdToken" /> with.</summary>
    public string? Nonce { get; set; }
}
