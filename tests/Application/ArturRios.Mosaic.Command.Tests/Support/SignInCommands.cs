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

    public static VerifyTwoFactorCommand Verify(Action<VerifyTwoFactorCommand>? change = null)
    {
        var command = new VerifyTwoFactorCommand { ChallengeToken = ChallengeToken, Code = Code, Device = Device() };
        change?.Invoke(command);

        return command;
    }
}
