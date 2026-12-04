using ArturRios.Mosaic.Command.Input;

namespace ArturRios.Mosaic.Command.Tests.Support;

/// <summary>Registrations the tests start from: every field valid, then one changed.</summary>
public static class RegisterCommands
{
    public const string Code = "ABCD-EFGH-IJKL";
    public const string Password = "correct horse battery";

    public static readonly string EncryptionKey = Convert.ToBase64String(Enumerable.Repeat((byte)1, 32).ToArray());
    public static readonly string SigningKey = Convert.ToBase64String(Enumerable.Repeat((byte)2, 32).ToArray());

    public static RegisterCommand Valid(Action<RegisterCommand>? change = null, Action<RegisterDeviceInput>? device = null)
    {
        var input = new RegisterDeviceInput
        {
            Name = "Ada's laptop",
            Platform = "Linux",
            Client = "App",
            EncryptionPublicKey = EncryptionKey,
            SigningPublicKey = SigningKey
        };
        device?.Invoke(input);

        var command = new RegisterCommand
        {
            InvitationCode = Code,
            Name = "Ada Lovelace",
            Email = "ada@example.com",
            Password = Password,
            Device = input
        };
        change?.Invoke(command);

        return command;
    }
}
