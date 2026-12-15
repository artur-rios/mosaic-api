using System.Net;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Infrastructure.Configuration;
using ArturRios.Mosaic.Infrastructure.Paddle;
using ArturRios.Mosaic.Infrastructure.Tests.Support;
using ArturRios.Mosaic.Shared.Accounts;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Infrastructure.Tests.Configuration;

public class ServerSettingsTests
{
    [UnitFact]
    public void GivenEveryRequiredSetting_WhenRead_ThenThereIsNoProblemAndTheDefaultsApply()
    {
        // Arrange
        var values = TestSettings.Valid();

        // Act
        var settings = TestSettings.Read(values);

        // Assert
        Assert.True(settings.IsValid, string.Join("; ", settings.Problems));
        Assert.Same(settings, settings.EnsureValid());
        Assert.False(settings.Payments.Enabled);
        Assert.Null(settings.Payments.Paddle);
        Assert.Equal(9464, settings.MetricsPort);
        Assert.Equal("logs", settings.LogPath);
        Assert.Equal(TimeSpan.FromDays(30), settings.LogRetention);
        Assert.Empty(settings.CorsOrigins);
        Assert.Empty(settings.TrustedProxies);
        Assert.Equal(TimeSpan.FromSeconds(900), settings.DeviceSessions.AccessTokenLifetime);
        Assert.Equal(TimeSpan.FromDays(30), settings.DeviceSessions.RenewalTokenLifetime);
        Assert.Equal(new Uri("http://heimdall.test/base/"), settings.Heimdall.BaseUrl);
        Assert.Equal(Guid.Parse(TestSettings.ScopeId), settings.Heimdall.ScopeId);
        Assert.Equal(new Uri(TestSettings.JwksUrl), settings.Heimdall.JwksUrl);
        Assert.Equal(TestSettings.HeimdallIssuer, settings.Heimdall.TokenIssuer);
        Assert.Equal(TestSettings.HeimdallAudience, settings.Heimdall.TokenAudience);
        Assert.Null(settings.Heimdall.CallerKey);
        Assert.Equal(Path.GetFullPath(values["MOSAIC_STORAGE_PATH"]!), settings.Storage.RootPath);
        Assert.Equal(new AccountLimits(false, null), settings.AccountLimits);
        Assert.Equal(10 * 1024 * 1024, settings.CalendarFeed.MaxBytes);
        Assert.Empty(settings.CalendarFeed.TestHosts);
    }

    [UnitTheory]
    [InlineData("ASPNETCORE_ENVIRONMENT")]
    [InlineData("DOTNET_ENVIRONMENT")]
    public void GivenCalendarFeedTestHostsInTheE2EEnvironment_WhenRead_ThenTheyAreTaken(string variable)
    {
        // Arrange
        var values = TestSettings.Valid();
        values[variable] = "E2E";
        values["MOSAIC_CALENDAR_FEED_TEST_HOSTS"] = "calendar-feed";

        // Act
        var settings = TestSettings.Read(values);

        // Assert
        Assert.True(settings.IsValid, string.Join("; ", settings.Problems));
        Assert.True(settings.CalendarFeed.IsTestHost("calendar-feed"));
    }

    [UnitFact]
    public void GivenCalendarFeedTestHostsWithoutAnEnvironment_WhenRead_ThenTheServerWouldNotStart()
    {
        // Arrange: no environment is Production.
        var values = TestSettings.Valid();
        values["MOSAIC_CALENDAR_FEED_TEST_HOSTS"] = "calendar-feed";

        // Act
        var settings = TestSettings.Read(values);

        // Assert
        Assert.False(settings.IsValid);
        Assert.Contains(settings.Problems, problem => problem.StartsWith("MOSAIC_CALENDAR_FEED_TEST_HOSTS", StringComparison.Ordinal));
    }

    [UnitFact]
    public void GivenAnAccountQuotaWithoutPayments_WhenRead_ThenEveryAccountIsHeldToIt()
    {
        // Arrange
        var values = TestSettings.Valid();
        values["MOSAIC_QUOTA_ACCOUNT_BYTES"] = "5368709120";

        // Act
        var settings = TestSettings.Read(values);

        // Assert
        Assert.True(settings.IsValid, string.Join("; ", settings.Problems));
        Assert.Equal(new AccountLimits(false, 5_368_709_120), settings.AccountLimits);
    }

    [UnitFact]
    public void GivenAnAccountQuotaWithPayments_WhenRead_ThenItIsLeftToThePlans()
    {
        // Arrange
        var values = TestSettings.WithPayments();
        values["MOSAIC_QUOTA_ACCOUNT_BYTES"] = "1024";

        // Act
        var settings = TestSettings.Read(values);

        // Assert
        Assert.True(settings.IsValid, string.Join("; ", settings.Problems));
        Assert.Equal(new AccountLimits(true, null), settings.AccountLimits);
    }

    [UnitFact]
    public void GivenAnItemLimitWithoutPayments_WhenRead_ThenEveryItemIsHeldToIt()
    {
        // Arrange
        var values = TestSettings.Valid();
        values["MOSAIC_QUOTA_ITEM_BYTES"] = "104857600";

        // Act
        var settings = TestSettings.Read(values);

        // Assert
        Assert.True(settings.IsValid, string.Join("; ", settings.Problems));
        Assert.Equal(new AccountLimits(false, null, 104_857_600), settings.AccountLimits);
    }

    [UnitFact]
    public void GivenAnItemLimitWithPayments_WhenRead_ThenItIsLeftToThePlans()
    {
        // Arrange
        var values = TestSettings.WithPayments();
        values["MOSAIC_QUOTA_ITEM_BYTES"] = "1024";

        // Act
        var settings = TestSettings.Read(values);

        // Assert
        Assert.True(settings.IsValid, string.Join("; ", settings.Problems));
        Assert.Equal(new AccountLimits(true, null), settings.AccountLimits);
    }

    [UnitTheory]
    [InlineData("0")]
    [InlineData("a hundred megabytes")]
    public void GivenAnItemLimitThatIsNotAPositiveWholeNumber_WhenRead_ThenItIsAProblem(string limit)
    {
        // Arrange
        var values = TestSettings.Valid();
        values["MOSAIC_QUOTA_ITEM_BYTES"] = limit;

        // Act
        var settings = TestSettings.Read(values);

        // Assert
        Assert.StartsWith("MOSAIC_QUOTA_ITEM_BYTES is not a whole number", Assert.Single(settings.Problems));
    }

    [UnitFact]
    public void GivenNoTrashRetention_WhenRead_ThenTheTrashKeepsAnItemFor30Days()
    {
        // Act
        var settings = TestSettings.Read(TestSettings.Valid());

        // Assert
        Assert.Equal(TimeSpan.FromDays(30), settings.Trash.Retention);
    }

    [UnitFact]
    public void GivenATrashRetention_WhenRead_ThenTheTrashKeepsAnItemThatLong()
    {
        // Arrange
        var values = TestSettings.Valid();
        values["MOSAIC_TRASH_RETENTION_DAYS"] = "60";

        // Act
        var settings = TestSettings.Read(values);

        // Assert
        Assert.True(settings.IsValid, string.Join("; ", settings.Problems));
        Assert.Equal(TimeSpan.FromDays(60), settings.Trash.Retention);
    }

    [UnitTheory]
    [InlineData("0")]
    [InlineData("3651")]
    [InlineData("a month")]
    public void GivenATrashRetentionOutsideADayToTenYears_WhenRead_ThenItIsAProblem(string retention)
    {
        // Arrange
        var values = TestSettings.Valid();
        values["MOSAIC_TRASH_RETENTION_DAYS"] = retention;

        // Act
        var settings = TestSettings.Read(values);

        // Assert
        Assert.StartsWith("MOSAIC_TRASH_RETENTION_DAYS is not a whole number", Assert.Single(settings.Problems));
    }

    [UnitFact]
    public void GivenNoVaultRetention_WhenRead_ThenAnEndedSubscriptionsVaultIsKept30Days()
    {
        // Act
        var settings = TestSettings.Read(TestSettings.Valid());

        // Assert
        Assert.Equal(TimeSpan.FromDays(30), settings.Subscriptions.VaultRetention);
    }

    [UnitFact]
    public void GivenAVaultRetention_WhenRead_ThenAnEndedSubscriptionsVaultIsKeptThatLong()
    {
        // Arrange
        var values = TestSettings.Valid();
        values["MOSAIC_SUBSCRIPTION_VAULT_RETENTION_DAYS"] = "45";

        // Act
        var settings = TestSettings.Read(values);

        // Assert
        Assert.True(settings.IsValid, string.Join("; ", settings.Problems));
        Assert.Equal(TimeSpan.FromDays(45), settings.Subscriptions.VaultRetention);
    }

    [UnitTheory]
    [InlineData("0")]
    [InlineData("3651")]
    [InlineData("a month")]
    public void GivenAVaultRetentionOutsideADayToTenYears_WhenRead_ThenItIsAProblem(string retention)
    {
        // Arrange
        var values = TestSettings.Valid();
        values["MOSAIC_SUBSCRIPTION_VAULT_RETENTION_DAYS"] = retention;

        // Act
        var settings = TestSettings.Read(values);

        // Assert
        Assert.StartsWith("MOSAIC_SUBSCRIPTION_VAULT_RETENTION_DAYS is not a whole number", Assert.Single(settings.Problems));
    }

    [UnitFact]
    public void GivenNoDowngradeWarningDays_WhenRead_ThenDevicesAreWarnedAWeekBeforeTheRenewal()
    {
        // Act
        var settings = TestSettings.Read(TestSettings.Valid());

        // Assert
        Assert.Equal(TimeSpan.FromDays(7), settings.Subscriptions.DowngradeWarning);
    }

    [UnitFact]
    public void GivenDowngradeWarningDays_WhenRead_ThenDevicesAreWarnedThatLongBeforeTheRenewal()
    {
        // Arrange
        var values = TestSettings.Valid();
        values["MOSAIC_SUBSCRIPTION_DOWNGRADE_WARNING_DAYS"] = "14";

        // Act
        var settings = TestSettings.Read(values);

        // Assert
        Assert.True(settings.IsValid, string.Join("; ", settings.Problems));
        Assert.Equal(TimeSpan.FromDays(14), settings.Subscriptions.DowngradeWarning);
    }

    [UnitTheory]
    [InlineData("0")]
    [InlineData("61")]
    [InlineData("a week")]
    public void GivenDowngradeWarningDaysOutsideADayToSixtyDays_WhenRead_ThenItIsAProblem(string days)
    {
        // Arrange
        var values = TestSettings.Valid();
        values["MOSAIC_SUBSCRIPTION_DOWNGRADE_WARNING_DAYS"] = days;

        // Act
        var settings = TestSettings.Read(values);

        // Assert
        Assert.StartsWith("MOSAIC_SUBSCRIPTION_DOWNGRADE_WARNING_DAYS is not a whole number",
            Assert.Single(settings.Problems));
    }

    [UnitFact]
    public void GivenNoPairingLifetime_WhenRead_ThenAPairingWorksForTenMinutes()
    {
        // Act
        var settings = TestSettings.Read(TestSettings.Valid());

        // Assert
        Assert.Equal(TimeSpan.FromSeconds(600), settings.Pairings.Lifetime);
    }

    [UnitFact]
    public void GivenAPairingLifetime_WhenRead_ThenAPairingWorksThatLong()
    {
        // Arrange
        var values = TestSettings.Valid();
        values["MOSAIC_PAIRING_LIFETIME_SECONDS"] = "300";

        // Act
        var settings = TestSettings.Read(values);

        // Assert
        Assert.True(settings.IsValid, string.Join("; ", settings.Problems));
        Assert.Equal(TimeSpan.FromSeconds(300), settings.Pairings.Lifetime);
    }

    [UnitTheory]
    [InlineData("59")]
    [InlineData("3601")]
    [InlineData("ten minutes")]
    public void GivenAPairingLifetimeOutsideOneMinuteToAnHour_WhenRead_ThenItIsAProblem(string lifetime)
    {
        // Arrange
        var values = TestSettings.Valid();
        values["MOSAIC_PAIRING_LIFETIME_SECONDS"] = lifetime;

        // Act
        var settings = TestSettings.Read(values);

        // Assert
        Assert.StartsWith("MOSAIC_PAIRING_LIFETIME_SECONDS is not a whole number", Assert.Single(settings.Problems));
    }

    [UnitTheory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("five gigabytes")]
    public void GivenAnAccountQuotaThatIsNotAPositiveWholeNumber_WhenRead_ThenItIsAProblem(string quota)
    {
        // Arrange
        var values = TestSettings.Valid();
        values["MOSAIC_QUOTA_ACCOUNT_BYTES"] = quota;

        // Act
        var settings = TestSettings.Read(values);

        // Assert
        Assert.StartsWith("MOSAIC_QUOTA_ACCOUNT_BYTES is not a whole number", Assert.Single(settings.Problems));
    }

    [UnitFact]
    public void GivenNoSettingAtAll_WhenRead_ThenEveryRequiredSettingIsNamed()
    {
        // Arrange
        var values = new Dictionary<string, string?>();

        // Act
        var settings = TestSettings.Read(values);

        // Assert
        Assert.Equal(
        [
            "MOSAIC_DATA_CONNECTIONSTRING is not set",
            "MOSAIC_DATA_DATABASETYPE is not set",
            "MOSAIC_STORAGE_PATH is not set",
            "MOSAIC_HEIMDALL_BASE_URL is not set",
            "MOSAIC_HEIMDALL_SCOPE_ID is not set",
            "MOSAIC_HEIMDALL_JWKS_URL is not set",
            "MOSAIC_HEIMDALL_TOKEN_ISSUER is not set",
            "MOSAIC_HEIMDALL_TOKEN_AUDIENCE is not set",
            "MOSAIC_AUTH_SIGNING_KEY is not set",
            "MOSAIC_AUTH_ISSUER is not set",
            "MOSAIC_AUTH_AUDIENCE is not set"
        ], settings.Problems);
        var thrown = Assert.Throws<InvalidConfigurationException>(() => settings.EnsureValid());
        Assert.Equal(settings.Problems, thrown.Problems);
    }

    [UnitFact]
    public void GivenADatabaseOtherThanPostgreSql_WhenRead_ThenItIsAProblem()
    {
        // Arrange
        var values = TestSettings.Valid();
        values["MOSAIC_DATA_DATABASETYPE"] = "SqlServer";

        // Act
        var settings = TestSettings.Read(values);

        // Assert
        Assert.Equal("MOSAIC_DATA_DATABASETYPE must be PostgreSql", Assert.Single(settings.Problems));
    }

    [UnitFact]
    public void GivenPaymentsOnWithoutPaddle_WhenRead_ThenEveryPaddleSettingIsNamed()
    {
        // Arrange
        var values = TestSettings.Valid();
        values["MOSAIC_PAYMENTS_ENABLED"] = "true";

        // Act
        var settings = TestSettings.Read(values);

        // Assert
        Assert.Equal(
        [
            "MOSAIC_PADDLE_ENVIRONMENT is not set",
            "MOSAIC_PADDLE_PRICE_SYNC_MONTHLY is not set",
            "MOSAIC_PADDLE_PRICE_SYNC_YEARLY is not set",
            "MOSAIC_PADDLE_PRICE_SYNCPLUS_MONTHLY is not set",
            "MOSAIC_PADDLE_PRICE_SYNCPLUS_YEARLY is not set",
            "MOSAIC_PADDLE_PRICE_SYNCPRO_MONTHLY is not set",
            "MOSAIC_PADDLE_PRICE_SYNCPRO_YEARLY is not set",
            "MOSAIC_PADDLE_API_KEY is not set",
            "MOSAIC_PADDLE_NOTIFICATION_SECRET is not set",
            "MOSAIC_PADDLE_CLIENT_TOKEN is not set"
        ], settings.Problems);
    }

    [UnitFact]
    public void GivenPaymentsOnWithEveryPaddleSetting_WhenRead_ThenPaddleIsConfigured()
    {
        // Arrange
        var values = TestSettings.WithPayments();

        // Act
        var settings = TestSettings.Read(values);

        // Assert
        Assert.True(settings.IsValid, string.Join("; ", settings.Problems));
        var paddle = settings.Payments.Paddle!;
        Assert.True(settings.Payments.Enabled);
        Assert.Equal(PaddleEnvironment.Sandbox, paddle.Environment);
        Assert.Equal(new Uri("https://sandbox-api.paddle.com/"), paddle.ApiBaseUrl);
        Assert.Equal(TestSettings.ApiKey, paddle.ApiKey);
        Assert.Equal(TestSettings.NotificationSecret, paddle.NotificationSecret);
        Assert.Equal(TimeSpan.FromSeconds(5), paddle.SignatureTolerance);
        Assert.Equal(6, paddle.Prices.Count);
        Assert.Equal("pri_unit_syncplus_yearly", paddle.Prices[(Plan.SyncPlus, BillingPeriod.Yearly)]);
    }

    [UnitFact]
    public void GivenPaddlesLiveEnvironmentAndATolerance_WhenRead_ThenTheLiveApiAndTheToleranceAreUsed()
    {
        // Arrange
        var values = TestSettings.WithPayments();
        values["MOSAIC_PADDLE_ENVIRONMENT"] = "Production";
        values["MOSAIC_PADDLE_SIGNATURE_TOLERANCE_SECONDS"] = "30";

        // Act
        var paddle = TestSettings.Read(values).Payments.Paddle!;

        // Assert
        Assert.Equal(PaddleEnvironment.Production, paddle.Environment);
        Assert.Equal(new Uri("https://api.paddle.com/"), paddle.ApiBaseUrl);
        Assert.Equal(TimeSpan.FromSeconds(30), paddle.SignatureTolerance);
    }

    [UnitFact]
    public void GivenAPaddleTestApiInTheE2EEnvironment_WhenRead_ThenPaddleIsReachedThere()
    {
        // Arrange
        var values = TestSettings.WithPayments();
        values["ASPNETCORE_ENVIRONMENT"] = "E2E";
        values["MOSAIC_PADDLE_TEST_API_URL"] = "http://paddle:8080/";

        // Act
        var settings = TestSettings.Read(values);

        // Assert
        Assert.True(settings.IsValid, string.Join("; ", settings.Problems));
        Assert.Equal(new Uri("http://paddle:8080/"), settings.Payments.Paddle!.TestApiUrl);
        Assert.Equal(new Uri("http://paddle:8080/"), settings.Payments.Paddle.ApiBaseUrl);
    }

    [UnitTheory]
    [InlineData(null)]
    [InlineData("Production")]
    [InlineData("Development")]
    public void GivenAPaddleTestApiOutsideTheE2EEnvironment_WhenRead_ThenItIsAProblem(string? environment)
    {
        // Arrange
        var values = TestSettings.WithPayments();
        values["ASPNETCORE_ENVIRONMENT"] = environment;
        values["MOSAIC_PADDLE_TEST_API_URL"] = "http://paddle:8080/";

        // Act
        var settings = TestSettings.Read(values);

        // Assert
        Assert.Equal("MOSAIC_PADDLE_TEST_API_URL is for the end-to-end tests only: it is refused outside the E2E environment",
            Assert.Single(settings.Problems));
        Assert.Null(settings.Payments.Paddle!.TestApiUrl);
        Assert.Equal(new Uri("https://sandbox-api.paddle.com/"), settings.Payments.Paddle.ApiBaseUrl);
    }

    [UnitTheory]
    [InlineData("paddle:8080")]
    [InlineData("ftp://paddle/")]
    [InlineData("http://user:secret@paddle/")]
    public void GivenAPaddleTestApiThatIsNotAnAddress_WhenRead_ThenItIsAProblem(string value)
    {
        // Arrange
        var values = TestSettings.WithPayments();
        values["ASPNETCORE_ENVIRONMENT"] = "E2E";
        values["MOSAIC_PADDLE_TEST_API_URL"] = value;

        // Act
        var settings = TestSettings.Read(values);

        // Assert
        Assert.Equal("MOSAIC_PADDLE_TEST_API_URL is not an http or https address", Assert.Single(settings.Problems));
    }

    [UnitFact]
    public void GivenAnUnknownPaddleEnvironment_WhenRead_ThenItIsAProblem()
    {
        // Arrange
        var values = TestSettings.WithPayments();
        values["MOSAIC_PADDLE_ENVIRONMENT"] = "staging";

        // Act
        var settings = TestSettings.Read(values);

        // Assert
        Assert.Equal("MOSAIC_PADDLE_ENVIRONMENT is neither sandbox nor production", Assert.Single(settings.Problems));
    }

    [UnitFact]
    public void GivenAPaymentsFlagThatIsNotABoolean_WhenRead_ThenItIsAProblem()
    {
        // Arrange
        var values = TestSettings.Valid();
        values["MOSAIC_PAYMENTS_ENABLED"] = "on";

        // Act
        var settings = TestSettings.Read(values);

        // Assert
        Assert.Equal("MOSAIC_PAYMENTS_ENABLED is neither true nor false", Assert.Single(settings.Problems));
        Assert.False(settings.Payments.Enabled);
    }

    [UnitFact]
    public void GivenOriginsAndProxies_WhenRead_ThenTheyAreParsed()
    {
        // Arrange
        var values = TestSettings.Valid();
        values["MOSAIC_CORS_ORIGINS"] = "https://mosaic.example, http://localhost:5173/";
        values["MOSAIC_TRUSTED_PROXIES"] = "10.0.0.1, 172.16.0.0/12, ::1";
        values["MOSAIC_METRICS_PORT"] = "0";
        values["MOSAIC_LOG_PATH"] = "/var/log/mosaic";
        values["MOSAIC_LOG_RETENTION_DAYS"] = "90";

        // Act
        var settings = TestSettings.Read(values);

        // Assert
        Assert.True(settings.IsValid, string.Join("; ", settings.Problems));
        Assert.Equal(["https://mosaic.example", "http://localhost:5173"], settings.CorsOrigins);
        Assert.Equal([IPAddress.Parse("10.0.0.1"), IPAddress.IPv6Loopback], settings.TrustedProxies);
        Assert.Equal(System.Net.IPNetwork.Parse("172.16.0.0/12"), Assert.Single(settings.TrustedNetworks));
        Assert.Equal(0, settings.MetricsPort);
        Assert.Equal("/var/log/mosaic", settings.LogPath);
        Assert.Equal(TimeSpan.FromDays(90), settings.LogRetention);
    }

    [UnitFact]
    public void GivenAnOriginWithAPathAndAProxyThatIsNotAnAddress_WhenRead_ThenBothAreProblems()
    {
        // Arrange
        var values = TestSettings.Valid();
        values["MOSAIC_CORS_ORIGINS"] = "https://mosaic.example/app";
        values["MOSAIC_TRUSTED_PROXIES"] = "proxy.internal";

        // Act
        var settings = TestSettings.Read(values);

        // Assert
        Assert.Equal(
        [
            "MOSAIC_CORS_ORIGINS holds an entry that is not an origin such as https://mosaic.example",
            "MOSAIC_TRUSTED_PROXIES holds an entry that is neither an address nor a CIDR network"
        ], settings.Problems);
    }

    [UnitFact]
    public void GivenAnInvalidSigningKey_WhenRead_ThenTheProblemNeverContainsTheKey()
    {
        // Arrange
        var values = TestSettings.Valid();
        values["MOSAIC_AUTH_SIGNING_KEY"] = "short-key-value";
        values["MOSAIC_AUTH_SIGNING_KEY_PREVIOUS"] = "another-short-key";

        // Act
        var settings = TestSettings.Read(values);

        // Assert
        Assert.Equal(2, settings.Problems.Count);
        Assert.All(settings.Problems, problem =>
        {
            Assert.DoesNotContain("short-key-value", problem);
            Assert.DoesNotContain("another-short-key", problem);
        });
    }

    [UnitFact]
    public void GivenACallerKey_WhenRead_ThenHeimdallIsReachedWithIt()
    {
        // Arrange
        var values = TestSettings.Valid();
        values["MOSAIC_HEIMDALL_CALLER_KEY"] = TestSettings.CallerKey;

        // Act
        var settings = TestSettings.Read(values);

        // Assert
        Assert.True(settings.IsValid, string.Join("; ", settings.Problems));
        Assert.Equal(TestSettings.CallerKey, settings.Heimdall.CallerKey);
    }

    [UnitFact]
    public void GivenACallerKeyShorterThanHeimdallAccepts_WhenRead_ThenItIsAProblemThatNeverContainsTheKey()
    {
        // Arrange
        var values = TestSettings.Valid();
        values["MOSAIC_HEIMDALL_CALLER_KEY"] = "short-caller-key";

        // Act
        var settings = TestSettings.Read(values);

        // Assert
        var problem = Assert.Single(settings.Problems);
        Assert.StartsWith("MOSAIC_HEIMDALL_CALLER_KEY must be at least 32 characters", problem);
        Assert.DoesNotContain("short-caller-key", problem);
    }

    [UnitFact]
    public void GivenAJwksAddressThatIsNotHttp_WhenRead_ThenItIsAProblem()
    {
        // Arrange
        var values = TestSettings.Valid();
        values["MOSAIC_HEIMDALL_JWKS_URL"] = "ftp://heimdall.test/jwks.json";

        // Act
        var settings = TestSettings.Read(values);

        // Assert
        Assert.Equal(["MOSAIC_HEIMDALL_JWKS_URL is not an absolute http or https address"], settings.Problems);
    }
}
