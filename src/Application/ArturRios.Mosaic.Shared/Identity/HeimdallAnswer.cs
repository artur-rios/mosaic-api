namespace ArturRios.Mosaic.Shared.Identity;

/// <summary>
///     Heimdall's response envelope (its <c>DataOutput</c>): the data, and its canonical errors and messages. The
///     errors are read to decide what to answer, and are never passed on to the app (FR-AC-17).
/// </summary>
/// <typeparam name="T">The data's type.</typeparam>
public sealed record HeimdallAnswer<T>(T? Data, IReadOnlyList<string>? Errors = null, IReadOnlyList<string>? Messages = null)
{
    /// <summary>Heimdall's errors; empty when it sent none.</summary>
    public IReadOnlyList<string> ErrorList => Errors ?? [];
}

/// <summary>Heimdall's answer to an invitation code check: only whether the code would be accepted now.</summary>
public sealed record HeimdallInvitationCheck(bool Valid);

/// <summary>Heimdall's answer to a registration with an invitation code: the public identifier of the new identity.</summary>
public sealed record HeimdallRegistration(Guid? PersonId);

/// <summary>
///     Heimdall's answer to a sign-in: its token, or a two-factor challenge (UC-02), and whether processing of the
///     identity is restricted, which makes the token one Mosaic does not accept.
/// </summary>
public sealed record HeimdallSignIn(string? Token, bool RequiresTwoFactor, bool ProcessingRestricted);

/// <summary>A registration relayed to Heimdall in Mosaic's scope (FR-AC-01). Never logged.</summary>
public sealed record HeimdallRegistrationRequest(string Name, string Email, string Password, string InvitationCode);
