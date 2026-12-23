using System.Text.RegularExpressions;
using ArturRios.Mosaic.Infrastructure.Billing;
using ArturRios.Mosaic.WebApi.Tests.Support;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.WebApi.Tests.Configuration;

/// <summary>
///     The repository's docker-compose.yml, the file yggdrasil deploys, hands the container only the settings it lists:
///     a setting the environment sets but the file leaves out never reaches the server, which then runs on its default,
///     or refuses to start for want of it.
/// </summary>
public sealed partial class DockerComposeSettingsTests
{
    /// <summary>
    ///     <c>MOSAIC_DATA</c> is the prefix of the two database settings, not a setting; the end-to-end tests' fake
    ///     Moneta address is never a deployment's.
    /// </summary>
    private static readonly HashSet<string> s_notDeployed = ["MOSAIC_DATA", PaymentsOptions.TestApiUrlVariable];

    [UnitFact]
    public void GivenTheSettingsTheServerReads_WhenTheComposeFileIsRead_ThenEveryOneIsForwarded()
    {
        var forwarded = Forwarded();

        var missing = Directory.GetFiles(Path.Combine(Repository.Root, "src"), "*.cs", SearchOption.AllDirectories)
            .SelectMany(file => Setting().Matches(File.ReadAllText(file)).Select(match => match.Value))
            .Where(name => !s_notDeployed.Contains(name))
            .Where(name => !forwarded.Contains(name))
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.True(missing.Count == 0, "docker-compose.yml does not forward: " + string.Join(", ", missing));
    }

    [UnitFact]
    public void GivenTheEnvExamples_WhenTheComposeFileIsRead_ThenEverySettingTheySetIsForwarded()
    {
        var forwarded = Forwarded();
        var examples = Directory.GetFiles(Path.Combine(Repository.Root, "docker"), "*.env.example");
        Assert.NotEmpty(examples);

        var missing = examples
            .SelectMany(File.ReadAllLines)
            .Select(line => ExampleSetting().Match(line))
            .Where(match => match.Success)
            .Select(match => match.Groups[1].Value)
            .Where(name => !forwarded.Contains(name))
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.True(missing.Count == 0, "docker-compose.yml does not forward: " + string.Join(", ", missing));
    }

    [UnitFact]
    public void GivenTheComposeFile_WhenRead_ThenTheTestsFakeMonetaAddressIsNotForwarded()
    {
        Assert.DoesNotContain(PaymentsOptions.TestApiUrlVariable, Forwarded());
    }

    /// <summary>
    ///     yggdrasil sets <c>MOSAIC_DATA_CONNECTIONSTRING</c> whole. A <c>${NAME:?}</c> anywhere in the file makes
    ///     <c>ygg setup</c> ask for NAME, so the fallback assembled from the <c>DB_*</c> variables must require none.
    /// </summary>
    [UnitFact]
    public void GivenTheComposeFile_WhenItsConnectionStringFallbackIsRead_ThenItRequiresNoDbVariable()
    {
        var compose = File.ReadAllText(Path.Combine(Repository.Root, "docker-compose.yml"));

        var required = RequiredDbVariable().Matches(compose).Select(match => match.Groups[1].Value).ToList();

        Assert.True(required.Count == 0, "docker-compose.yml requires: " + string.Join(", ", required));
    }

    private static HashSet<string> Forwarded()
    {
        var compose = File.ReadAllText(Path.Combine(Repository.Root, "docker-compose.yml"));

        return [.. ForwardedSetting().Matches(compose).Select(match => match.Groups[1].Value)];
    }

    /// <summary>A whole setting's name: not a prefix such as <c>MOSAIC_RATE_LIMIT_</c> or <c>MOSAIC_CALENDAR_FEED_*</c>.</summary>
    [GeneratedRegex(@"\bMOSAIC_[A-Z0-9_]*[A-Z0-9](?![A-Z0-9_])")]
    private static partial Regex Setting();

    [GeneratedRegex(@"^\s+(MOSAIC_[A-Z0-9_]+):", RegexOptions.Multiline)]
    private static partial Regex ForwardedSetting();

    [GeneratedRegex(@"^\s*#?\s*(MOSAIC_[A-Z0-9_]+)=")]
    private static partial Regex ExampleSetting();

    [GeneratedRegex(@"\$\{(DB_[A-Z0-9_]+):\?")]
    private static partial Regex RequiredDbVariable();
}
