using System.Text;
using ArturRios.Mosaic.Command.Input;

namespace ArturRios.Mosaic.Command.Tests.Support;

/// <summary>Sign-ins and challenge answers the tests start from: every field valid, then one changed.</summary>
public static class SignInCommands
{
    public const string Email = "ada@example.com";
    public const string Password = "an old password";
    public const string ChallengeToken = "heimdall.challenge.token";
    public const string Code = "123456";
    public const string RecoveryCode = "ABCD-EFGH-IJKL-MNOP";
    public const string GoogleSubject = "108712345678901234567";
    public const string Nonce = "a-nonce-of-the-app's-own";
    public const string InvitationCode = "MOSA-ICIN-VITE";

    /// <summary>A Google ID token's shape: a header, the claims and a signature, base64url-encoded; never verified here.</summary>
    public static string GoogleIdToken(string? subject = GoogleSubject)
    {
        static string Encode(string json) =>
            Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        var claims = subject is null
            ? """{"email":"ada@example.com"}"""
            : $$"""{"sub":"{{subject}}","email":"ada@example.com","email_verified":true}""";

        return $"{Encode("""{"alg":"RS256","kid":"google-key"}""")}.{Encode(claims)}.c2lnbmF0dXJl";
    }

    public static RegisterDeviceInput Device(Action<RegisterDeviceInput>? change = null)
    {
        var input = new RegisterDeviceInput
        {
            Name = "Ada's phone",
            Platform = "Android",
            Client = "App",
            EncryptionPublicKey = RegisterCommands.EncryptionKey,
            SigningPublicKey = RegisterCommands.SigningKey
        };
        change?.Invoke(input);

        return input;
    }

    public static SignInCommand Valid(Action<SignInCommand>? change = null, Action<RegisterDeviceInput>? device = null)
    {
        var command = new SignInCommand { Email = Email, Password = Password, Device = Device(device) };
        change?.Invoke(command);

        return command;
    }

    public static GoogleSignInCommand Google(Action<GoogleSignInCommand>? change = null,
        Action<RegisterDeviceInput>? device = null)
    {
        var command = new GoogleSignInCommand
        {
            IdToken = GoogleIdToken(),
            Nonce = Nonce,
            InvitationCode = InvitationCode,
            Device = Device(device)
        };
        change?.Invoke(command);

        return command;
    }

    public static VerifyTwoFactorCommand Verify(Action<VerifyTwoFactorCommand>? change = null)
    {
        var command = new VerifyTwoFactorCommand { ChallengeToken = ChallengeToken, Code = Code, Device = Device() };
        change?.Invoke(command);

        return command;
    }
}
