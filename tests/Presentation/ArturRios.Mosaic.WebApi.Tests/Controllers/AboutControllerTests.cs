using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ArturRios.Mosaic.WebApi.Controllers;
using ArturRios.Mosaic.WebApi.Tests.Support;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.WebApi.Tests.Controllers;

public partial class AboutControllerTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    [FunctionalFact]
    public async Task GivenTheRunningServer_WhenItsVersionIsAsked_ThenItIsTheBuildsReleaseNumberWithoutAToken()
    {
        // Arrange
        var server = StartServer();
        var expected = XDocument.Load(Path.Combine(Repository.Root, "Directory.Build.shared.props"))
            .Descendants("Version").Single().Value;

        // Act
        var response = await server.Client.GetAsync("/api/about", Token);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new AboutResponse(expected), await response.Content.ReadFromJsonAsync<AboutResponse>(Token));
    }

    [UnitFact]
    public void GivenTheChangelog_WhenItsLatestReleaseIsRead_ThenTheBuildsVersionFollowsIt()
    {
        // Arrange
        var changelog = File.ReadAllText(Path.Combine(Repository.Root, "CHANGELOG.md"));
        var version = XDocument.Load(Path.Combine(Repository.Root, "Directory.Build.shared.props"))
            .Descendants("Version").Single().Value;

        // Act
        var latest = ReleaseHeading().Match(changelog);

        // Assert: the version is the latest release's; before the first release, the one it will be.
        Assert.Contains("## [Unreleased]", changelog);
        Assert.Equal(latest.Success ? latest.Groups["version"].Value : "0.1.0", version);
    }

    [GeneratedRegex(@"^## \[(?<version>\d+\.\d+\.\d+)\]", RegexOptions.Multiline)]
    private static partial Regex ReleaseHeading();
}
