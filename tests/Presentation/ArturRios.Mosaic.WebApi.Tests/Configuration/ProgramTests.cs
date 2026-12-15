using ArturRios.Mosaic.WebApi.Tests.Support;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.WebApi.Tests.Configuration;

public class ProgramTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();

    private int Run(params string[] args) => Program.Run(args, _output, _error);

    [FunctionalFact]
    public void GivenEveryRequiredSetting_WhenTheConfigurationIsValidated_ThenItExitsZero()
    {
        // Arrange
        var flag = Program.ValidateConfigurationFlag;

        // Act
        var exitCode = Run(flag);

        // Assert
        Assert.Equal(0, exitCode);
        Assert.Equal("The configuration is valid.", _output.ToString().Trim());
        Assert.Empty(_error.ToString());
    }

    [FunctionalFact]
    public void GivenMissingSettings_WhenTheConfigurationIsValidated_ThenItExitsOneNamingEachOne()
    {
        // Arrange
        Env.Unset("MOSAIC_STORAGE_PATH", "MOSAIC_AUTH_ISSUER");

        // Act
        var exitCode = Run(Program.ValidateConfigurationFlag);

        // Assert
        Assert.Equal(1, exitCode);
        Assert.Equal(
        [
            "The configuration is invalid; the server will not start:",
            "  - MOSAIC_STORAGE_PATH is not set",
            "  - MOSAIC_AUTH_ISSUER is not set"
        ], _error.ToString().TrimEnd().Split(Environment.NewLine));
    }

    [FunctionalFact]
    public void GivenAnUnusableSecretAndPaymentsWithoutPaddle_WhenValidated_ThenNoSecretIsPrintedAndEveryPaddleSettingIsNamed()
    {
        // Arrange
        const string shortKey = "functional-short-key";
        Env.Set("MOSAIC_AUTH_SIGNING_KEY", shortKey);
        Env.Set("MOSAIC_PAYMENTS_ENABLED", "true");

        // Act
        var exitCode = Run(Program.ValidateConfigurationFlag);

        // Assert
        var printed = _output + _error.ToString();
        Assert.Equal(1, exitCode);
        Assert.DoesNotContain(shortKey, printed);
        Assert.DoesNotContain(FunctionalFixture.PreviousSigningKey, printed);
        Assert.DoesNotContain(Fixture.ConnectionString, printed);
        Assert.Contains("MOSAIC_AUTH_SIGNING_KEY must be at least 32 characters", printed);
        Assert.Contains("MOSAIC_PADDLE_NOTIFICATION_SECRET is not set", printed);
        Assert.Contains("MOSAIC_PADDLE_PRICE_SYNCPRO_YEARLY is not set", printed);
    }

    [FunctionalFact]
    public void GivenAMissingSetting_WhenTheServerStarts_ThenItRefusesToRun()
    {
        // Arrange
        Env.Unset("MOSAIC_HEIMDALL_BASE_URL");

        // Act
        var starting = () => StartServer();

        // Assert
        Assert.ThrowsAny<Exception>(starting);
    }

    [FunctionalTheory]
    [InlineData("MOSAIC_PADDLE_ENVIRONMENT")]
    [InlineData("MOSAIC_PADDLE_API_KEY")]
    [InlineData("MOSAIC_PADDLE_NOTIFICATION_SECRET")]
    [InlineData("MOSAIC_PADDLE_CLIENT_TOKEN")]
    [InlineData("MOSAIC_PADDLE_PRICE_SYNCPLUS_YEARLY")]
    public void GivenPaymentsOnWithAPaddleSettingMissing_WhenTheServerStarts_ThenItRefusesToRunNamingItAndNoSecret(
        string missing)
    {
        // Arrange
        foreach (var (name, value) in FunctionalFixture.PaymentsOn())
        {
            Env.Set(name, value);
        }

        Env.Unset(missing);

        // Act
        var starting = () => StartServer();
        var exitCode = Run(Program.ValidateConfigurationFlag);

        // Assert
        var refusal = Assert.ThrowsAny<Exception>(starting);
        var printed = _output + _error.ToString();
        Assert.Equal(1, exitCode);
        Assert.Contains($"{missing} is not set", printed);
        Assert.DoesNotContain(FunctionalFixture.PaddleApiKey, printed + refusal);
        Assert.DoesNotContain(FunctionalFixture.NotificationSecret, printed + refusal);
    }

    [FunctionalFact]
    public void GivenPaymentsOnWithEveryPaddleSetting_WhenTheConfigurationIsValidated_ThenItExitsZero()
    {
        // Arrange
        foreach (var (name, value) in FunctionalFixture.PaymentsOn())
        {
            Env.Set(name, value);
        }

        // Act
        var exitCode = Run(Program.ValidateConfigurationFlag);

        // Assert
        Assert.Equal(0, exitCode);
    }

    [FunctionalFact]
    public void GivenAMigratedDatabase_WhenMigratedAgain_ThenNothingIsAppliedAndItExitsZero()
    {
        // Arrange
        var flag = Program.MigrateFlag;

        // Act
        var exitCode = Run(flag);

        // Assert
        Assert.Equal(0, exitCode);
        Assert.Equal("The database is up to date; no migration to apply.", _output.ToString().Trim());
    }

    [FunctionalFact]
    public void GivenNoDatabaseSettings_WhenMigrating_ThenItExitsOneNamingThem()
    {
        // Arrange
        Env.Unset("MOSAIC_DATA_CONNECTIONSTRING");
        Env.Set("MOSAIC_DATA_DATABASETYPE", "MySql");

        // Act
        var exitCode = Run(Program.MigrateFlag);

        // Assert
        Assert.Equal(1, exitCode);
        Assert.Contains("MOSAIC_DATA_CONNECTIONSTRING is not set", _error.ToString());
        Assert.Contains("MOSAIC_DATA_DATABASETYPE must be PostgreSql", _error.ToString());
    }

    [FunctionalFact]
    public void GivenADatabaseThatCannotBeReached_WhenMigrating_ThenItExitsOneWithoutPrintingTheConnectionString()
    {
        // Arrange
        const string password = "functional-unreachable-password";
        Env.Set("MOSAIC_DATA_CONNECTIONSTRING",
            $"Host=127.0.0.1;Port=1;Database=mosaic;Username=mosaic;Password={password};Timeout=2");

        // Act
        var exitCode = Run(Program.MigrateFlag);

        // Assert
        Assert.Equal(1, exitCode);
        Assert.StartsWith("Could not apply the migrations:", _error.ToString());
        Assert.DoesNotContain(password, _error.ToString());
    }
}
