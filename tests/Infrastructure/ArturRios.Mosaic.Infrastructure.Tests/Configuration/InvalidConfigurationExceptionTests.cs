using ArturRios.Mosaic.Infrastructure.Configuration;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Infrastructure.Tests.Configuration;

public class InvalidConfigurationExceptionTests
{
    [UnitFact]
    public void GivenProblems_WhenTheExceptionIsMade_ThenItsMessageListsThemAll()
    {
        // Arrange
        string[] problems = ["MOSAIC_A is not set", "MOSAIC_B is not set"];

        // Act
        var exception = new InvalidConfigurationException(problems);

        // Assert
        Assert.Equal("The configuration is invalid: MOSAIC_A is not set; MOSAIC_B is not set", exception.Message);
        Assert.Equal(problems, exception.Problems);
    }
}
