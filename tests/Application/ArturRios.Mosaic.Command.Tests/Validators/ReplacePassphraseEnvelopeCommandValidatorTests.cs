using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Command.Validators;
using ArturRios.Mosaic.Domain.Vault;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Command.Tests.Validators;

public class ReplacePassphraseEnvelopeCommandValidatorTests
{
    private static readonly ReplacePassphraseEnvelopeCommandValidator s_validator = new();

    private static List<string> ErrorsOf(ReplacePassphraseEnvelopeCommand command) =>
        [.. s_validator.Validate(command).Errors.Select(error => error.ErrorMessage)];

    [UnitFact]
    public void GivenANewEnvelopeAndTheWrappedKeyItReplaces_WhenValidated_ThenThereIsNoError()
    {
        // Act
        var errors = ErrorsOf(VaultCommands.Replace(Guid.NewGuid()));

        // Assert
        Assert.Empty(errors);
    }

    [UnitTheory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void GivenTheNewEnvelopeOrTheReplacedKeyMissing_WhenValidated_ThenItSaysBothAreNeeded(bool envelope,
        bool replaced)
    {
        // Arrange
        var command = VaultCommands.Replace(Guid.NewGuid(), x =>
        {
            x.PassphraseEnvelope = envelope ? x.PassphraseEnvelope : null;
            x.ReplacedWrappedKey = replaced ? x.ReplacedWrappedKey : null;
        });

        // Act
        var errors = ErrorsOf(command);

        // Assert
        Assert.Equal([VaultMessages.PassphraseEnvelopeRequired], errors);
    }

    public static TheoryData<string, Action<VaultEnvelopeInput>> WrongEnvelopes() => new()
    {
        { "no wrapped key", x => x.WrappedKey = null },
        { "a wrapped key that is not base64", x => x.WrappedKey = "not base64!" },
        {
            "a wrapped key too long",
            x => x.WrappedKey = VaultCommands.Bytes(WrappedVaultKey.MaximumWrappedKeyLength + 1, 1)
        },
        { "no salt", x => x.Salt = null },
        { "a salt too short", x => x.Salt = VaultCommands.Bytes(WrappedVaultKey.MinimumSaltLength - 1, 1) },
        { "a salt too long", x => x.Salt = VaultCommands.Bytes(WrappedVaultKey.MaximumSaltLength + 1, 1) },
        { "no operations limit", x => x.OpsLimit = null },
        { "no operations", x => x.OpsLimit = 0 },
        { "no memory limit", x => x.MemLimit = null },
        { "too little memory", x => x.MemLimit = WrappedVaultKey.MinimumMemLimit - 1 },
        { "too much memory", x => x.MemLimit = WrappedVaultKey.MaximumMemLimit + 1 }
    };

    [UnitTheory]
    [MemberData(nameof(WrongEnvelopes))]
    public void GivenANewEnvelopeThatIsNotOneMosaicMakes_WhenValidated_ThenItSaysSo(string _,
        Action<VaultEnvelopeInput> change)
    {
        // Arrange
        var command = VaultCommands.Replace(Guid.NewGuid(), x => change(x.PassphraseEnvelope!));

        // Act
        var errors = ErrorsOf(command);

        // Assert
        Assert.Equal([VaultMessages.EnvelopeInvalid], errors);
    }

    [UnitTheory]
    [InlineData("")]
    [InlineData("not base64!")]
    public void GivenAReplacedKeyThatIsNotAWrappedKey_WhenValidated_ThenItSaysSo(string replaced)
    {
        // Arrange
        var command = VaultCommands.Replace(Guid.NewGuid(), x => x.ReplacedWrappedKey = replaced);

        // Act
        var errors = ErrorsOf(command);

        // Assert
        Assert.Equal([VaultMessages.ReplacedKeyInvalid], errors);
    }

    [UnitFact]
    public void GivenAReplacedKeyLongerThanAnyStored_WhenValidated_ThenItSaysSo()
    {
        // Arrange
        var command = VaultCommands.Replace(Guid.NewGuid(),
            x => x.ReplacedWrappedKey = VaultCommands.Bytes(WrappedVaultKey.MaximumWrappedKeyLength + 1, 1));

        // Act
        var errors = ErrorsOf(command);

        // Assert
        Assert.Equal([VaultMessages.ReplacedKeyInvalid], errors);
    }
}
