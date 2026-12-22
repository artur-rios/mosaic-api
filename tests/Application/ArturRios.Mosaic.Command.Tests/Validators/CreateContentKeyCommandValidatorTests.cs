using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Command.Validators;
using ArturRios.Mosaic.Domain.Vault;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Command.Tests.Validators;

public class CreateContentKeyCommandValidatorTests
{
    private static readonly CreateContentKeyCommandValidator s_validator = new();

    private static List<string> ErrorsOf(CreateContentKeyCommand command) =>
        [.. s_validator.Validate(command).Errors.Select(error => error.ErrorMessage)];

    [UnitFact]
    public void GivenAProjectKeyWithItsIdentifierAndWrappedKey_WhenValidated_ThenThereIsNoError()
    {
        // Act
        var errors = ErrorsOf(VaultCommands.CreateKey(Guid.NewGuid(), Guid.NewGuid()));

        // Assert
        Assert.Empty(errors);
    }

    public static TheoryData<string, Action<CreateContentKeyCommand>> WrongKeys() => new()
    {
        { "no identifier", x => x.Id = null },
        { "an identifier that is no UUID", x => x.Id = "project-key" },
        { "an empty UUID", x => x.Id = Guid.Empty.ToString() },
        { "no kind", x => x.Kind = null },
        { "a kind there is not", x => x.Kind = "Shared" },
        { "a kind in another case", x => x.Kind = "project" },
        { "no wrapped key", x => x.WrappedKey = null },
        { "a wrapped key that is not base64", x => x.WrappedKey = "not base64!" },
        {
            "a wrapped key too long",
            x => x.WrappedKey = VaultCommands.Bytes(WrappedContentKey.MaximumWrappedKeyLength + 1, 1)
        }
    };

    [UnitTheory]
    [MemberData(nameof(WrongKeys))]
    public void GivenAKeyThatIsNotOneMosaicMakes_WhenValidated_ThenItSaysSo(string _,
        Action<CreateContentKeyCommand> change)
    {
        // Act
        var errors = ErrorsOf(VaultCommands.CreateKey(Guid.NewGuid(), Guid.NewGuid(), change: change));

        // Assert
        Assert.Equal([VaultMessages.ContentKeyInvalid], errors);
    }

    [UnitFact]
    public void GivenThePersonalKind_WhenValidated_ThenItSaysOnlyAProjectsKeyIsMadeOnItsOwn()
    {
        // Act
        var errors = ErrorsOf(VaultCommands.CreateKey(Guid.NewGuid(), Guid.NewGuid(),
            change: x => x.Kind = VaultCommands.Personal));

        // Assert
        Assert.Equal([VaultMessages.ProjectKeyOnly], errors);
    }
}
