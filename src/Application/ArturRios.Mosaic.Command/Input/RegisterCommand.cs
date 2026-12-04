using ArturRios.Mediator.Command;

namespace ArturRios.Mosaic.Command.Input;

/// <summary>
///     A Visitor's registration with an invitation (UC-01 steps 3–5): <c>POST /api/auth/register</c>. The password,
///     the code and the email are never logged (NFR-10).
/// </summary>
public class RegisterCommand : BaseCommand
{
    public string? InvitationCode { get; set; }

    public string? Name { get; set; }

    public string? Email { get; set; }

    public string? Password { get; set; }

    /// <summary>The device registering, which is signed in with the account (FR-AC-09).</summary>
    public RegisterDeviceInput? Device { get; set; }
}

/// <summary>
///     The device signing in (FR-AC-09): its name, platform and client, and the public halves of its keys in base64.
///     A device registering is a full device; agent devices are added by pairing.
/// </summary>
public class RegisterDeviceInput
{
    /// <summary>Shown in the device list; blank names the device after its platform.</summary>
    public string? Name { get; set; }

    /// <summary><c>Android</c>, <c>Linux</c>, <c>Windows</c> or <c>Web</c>.</summary>
    public string? Platform { get; set; }

    /// <summary><c>App</c> or <c>Cli</c>.</summary>
    public string? Client { get; set; }

    /// <summary>The device's X25519 public key: 32 bytes in base64.</summary>
    public string? EncryptionPublicKey { get; set; }

    /// <summary>The device's Ed25519 public key: 32 bytes in base64.</summary>
    public string? SigningPublicKey { get; set; }
}
