using ArturRios.Mediator.Command;
using ArturRios.Mosaic.Command.Admin;
using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Command.Input;

/// <summary>
///     What the Owner's commands share (UC-77): the calling device, from its access token, never from the request, and
///     the re-authentication its body carries, exactly one of the owner's <see cref="Password" /> and the answer to the
///     challenge that password was answered with. None of them is ever logged (NFR-10).
/// </summary>
public abstract class OwnerCommand : BaseCommand
{
    /// <summary>The calling device's account, from its access token.</summary>
    public Guid AccountId { get; set; }

    /// <summary>The calling device's kind, from its access token: only a full device acts for the Owner.</summary>
    public DeviceKind DeviceKind { get; set; } = DeviceKind.Full;

    /// <summary>The account whose plan is granted or removed, named by the email it keeps (§4.2).</summary>
    public string? Email { get; set; }

    /// <summary>The Owner's password, signed in with at Heimdall without a scope under the email the account keeps.</summary>
    public string? Password { get; set; }

    /// <summary>The challenge a password re-authentication was answered with, sent back with its code.</summary>
    public string? ChallengeToken { get; set; }

    /// <summary>The code from the authenticator app or the email; or else <see cref="RecoveryCode" />.</summary>
    public string? Code { get; set; }

    /// <summary>One of the identity's recovery codes, instead of <see cref="Code" />.</summary>
    public string? RecoveryCode { get; set; }

    /// <summary>The re-authentication, as <see cref="OwnerCheck" /> takes it.</summary>
    public OwnerCredentials Credentials() => new(Password, ChallengeToken, Code, RecoveryCode);
}

/// <summary>
///     The Owner grants an account a plan (UC-77 steps 1–2, FR-BL-11): <c>POST /api/admin/grants</c> with
///     <c>{ email, plan, endsAt?, password | challengeToken + code | recoveryCode }</c>.
/// </summary>
public class GrantPlanCommand : OwnerCommand
{
    /// <summary><c>Sync</c>, <c>SyncPlus</c> or <c>SyncPro</c>.</summary>
    public string? Plan { get; set; }

    /// <summary>When the grant ends, in the future; <see langword="null" /> for none.</summary>
    public DateTimeOffset? EndsAt { get; set; }
}

/// <summary>
///     The Owner removes an account's grant (UC-77 step 4): <c>POST /api/admin/grants/removal</c> with
///     <c>{ email, password | challengeToken + code | recoveryCode }</c>.
/// </summary>
public class RemoveGrantCommand : OwnerCommand;
