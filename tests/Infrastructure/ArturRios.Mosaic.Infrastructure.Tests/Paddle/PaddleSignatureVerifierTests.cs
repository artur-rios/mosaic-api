using System.Text;
using ArturRios.Mosaic.Infrastructure.Paddle;
using ArturRios.Mosaic.Infrastructure.Tests.Support;
using ArturRios.Mosaic.Shared.Payments;
using ArturRios.Util.Test.Attributes;
using Microsoft.Extensions.Time.Testing;

namespace ArturRios.Mosaic.Infrastructure.Tests.Paddle;

public class PaddleSignatureVerifierTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
    private static readonly byte[] s_body = Encoding.UTF8.GetBytes("""{"notification_id":"ntf_01","event_type":"subscription.created"}""");

    private readonly FakeTimeProvider _clock = new(s_now);

    private PaddleSignatureVerifier Verifier(PaymentsOptions? payments = null) =>
        new(payments ?? Payments(), _clock);

    private static PaymentsOptions Payments(int toleranceSeconds = 5) => new()
    {
        Paddle = new PaddleOptions
        {
            NotificationSecret = TestSettings.NotificationSecret,
            SignatureTolerance = TimeSpan.FromSeconds(toleranceSeconds)
        }
    };

    private static string Header(DateTimeOffset at, string secret = TestSettings.NotificationSecret, byte[]? body = null)
    {
        var timestamp = at.ToUnixTimeSeconds().ToString();

        return $"ts={timestamp};h1={Convert.ToHexStringLower(PaddleSignatureVerifier.Sign(secret, timestamp, body ?? s_body))}";
    }

    [UnitFact]
    public void GivenAFreshNotificationSignedWithTheSecret_WhenVerified_ThenItIsValid()
    {
        // Arrange
        var header = Header(s_now);

        // Act
        var check = Verifier().Verify(header, s_body);

        // Assert
        Assert.Equal(PaddleSignatureCheck.Valid, check);
    }

    [UnitFact]
    public void GivenAKnownPaddleExample_WhenSigned_ThenTheSignatureIsTheHmacOfTimestampColonBody()
    {
        // Arrange
        var secret = "pdl_ntfset_example";
        var body = Encoding.UTF8.GetBytes("{}");

        // Act
        var signature = PaddleSignatureVerifier.Sign(secret, "1700000000", body);

        // Assert
        using var hmac = new System.Security.Cryptography.HMACSHA256(Encoding.UTF8.GetBytes(secret));
        Assert.Equal(hmac.ComputeHash(Encoding.UTF8.GetBytes("1700000000:{}")), signature);
    }

    [UnitTheory]
    [InlineData(-5)]
    [InlineData(5)]
    public void GivenATimestampAtTheEdgeOfTheTolerance_WhenVerified_ThenItIsValid(int seconds)
    {
        // Arrange
        var header = Header(s_now.AddSeconds(seconds));

        // Act
        var check = Verifier().Verify(header, s_body);

        // Assert
        Assert.Equal(PaddleSignatureCheck.Valid, check);
    }

    [UnitTheory]
    [InlineData(-6)]
    [InlineData(6)]
    [InlineData(-3600)]
    public void GivenATimestampBeyondTheTolerance_WhenVerified_ThenItIsStale(int seconds)
    {
        // Arrange
        var header = Header(s_now.AddSeconds(seconds));

        // Act
        var check = Verifier().Verify(header, s_body);

        // Assert
        Assert.Equal(PaddleSignatureCheck.Stale, check);
    }

    [UnitFact]
    public void GivenALongerConfiguredTolerance_WhenAnOlderNotificationIsVerified_ThenItIsValid()
    {
        // Arrange
        var header = Header(s_now.AddSeconds(-30));

        // Act
        var check = Verifier(Payments(toleranceSeconds: 30)).Verify(header, s_body);

        // Assert
        Assert.Equal(PaddleSignatureCheck.Valid, check);
    }

    [UnitFact]
    public void GivenASignatureMadeWithAnotherSecret_WhenVerified_ThenItIsAMismatch()
    {
        // Arrange
        var header = Header(s_now, secret: "pdl_ntfset_some_other_secret_value");

        // Act
        var check = Verifier().Verify(header, s_body);

        // Assert
        Assert.Equal(PaddleSignatureCheck.Mismatch, check);
    }

    [UnitFact]
    public void GivenABodyChangedAfterSigning_WhenVerified_ThenItIsAMismatch()
    {
        // Arrange
        var header = Header(s_now);
        var tampered = Encoding.UTF8.GetBytes("""{"notification_id":"ntf_02","event_type":"subscription.created"}""");

        // Act
        var check = Verifier().Verify(header, tampered);

        // Assert
        Assert.Equal(PaddleSignatureCheck.Mismatch, check);
    }

    [UnitFact]
    public void GivenASignatureForAnotherTimestamp_WhenVerified_ThenItIsAMismatch()
    {
        // Arrange
        var signed = Header(s_now);
        var header = signed.Replace($"ts={s_now.ToUnixTimeSeconds()}", $"ts={s_now.ToUnixTimeSeconds() + 1}");

        // Act
        var check = Verifier().Verify(header, s_body);

        // Assert
        Assert.Equal(PaddleSignatureCheck.Mismatch, check);
    }

    [UnitFact]
    public void GivenSeveralSignaturesDuringARotation_WhenOneMatches_ThenItIsValid()
    {
        // Arrange
        var good = Header(s_now);
        var header = $"ts={s_now.ToUnixTimeSeconds()};h1={new string('0', 64)};{good[(good.IndexOf(';') + 1)..]}";

        // Act
        var check = Verifier().Verify(header, s_body);

        // Assert
        Assert.Equal(PaddleSignatureCheck.Valid, check);
    }

    [UnitTheory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void GivenNoHeader_WhenVerified_ThenItIsMissing(string? header)
    {
        // Arrange
        var verifier = Verifier();

        // Act
        var check = verifier.Verify(header, s_body);

        // Assert
        Assert.Equal(PaddleSignatureCheck.Missing, check);
    }

    [UnitTheory]
    [InlineData("h1=0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("ts=1764763200")]
    [InlineData("ts=abc;h1=0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("ts=1;ts=2;h1=0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("ts=1;h1=00")]
    [InlineData("ts=1;h1=zz00000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("garbage")]
    [InlineData("=1;h1=0000000000000000000000000000000000000000000000000000000000000000")]
    public void GivenAHeaderNotShapedLikePaddles_WhenVerified_ThenItIsMalformed(string header)
    {
        // Arrange
        var verifier = Verifier();

        // Act
        var check = verifier.Verify(header, s_body);

        // Assert
        Assert.Equal(PaddleSignatureCheck.Malformed, check);
    }

    [UnitFact]
    public void GivenPaymentsOff_WhenAnythingIsVerified_ThenNothingVerifies()
    {
        // Arrange
        var header = Header(s_now);

        // Act
        var check = Verifier(PaymentsOptions.Disabled).Verify(header, s_body);

        // Assert
        Assert.Equal(PaddleSignatureCheck.Mismatch, check);
    }
}
