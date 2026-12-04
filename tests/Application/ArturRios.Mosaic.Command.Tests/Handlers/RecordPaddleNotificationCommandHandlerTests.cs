using System.Text;
using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mosaic.Command.Handlers;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Payments;
using ArturRios.Output;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Handlers;

public class RecordPaddleNotificationCommandHandlerTests
{
    private const string Signature = "ts=1;h1=signature";

    private static readonly DateTimeOffset s_now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeVerifier _verifier = new();
    private readonly AsyncFakeRepository<PaddleNotification, long> _notifications = new();
    private readonly FakeTimeProvider _clock = new(s_now);

    private RecordPaddleNotificationCommandHandler CreateHandler(IAsyncRepository<PaddleNotification, long>? repository = null) =>
        new(_verifier, repository ?? _notifications, _clock,
            NullLogger<RecordPaddleNotificationCommandHandler>.Instance);

    private static RecordPaddleNotificationCommand CommandFor(string body) => new()
    {
        RawBody = Encoding.UTF8.GetBytes(body),
        Signature = Signature
    };

    private static string Notification(string id = "ntf_01", string type = "subscription.created",
        string occurredAt = "2026-12-03T11:59:58.123456Z") =>
        $$$"""{"event_id":"evt_01","event_type":"{{{type}}}","occurred_at":"{{{occurredAt}}}","notification_id":"{{{id}}}","data":{"id":"sub_01"}}""";

    private void SignatureIs(PaddleSignatureCheck check) => _verifier.Answer = check;

    /// <summary>A verifier that answers what it is told and remembers what it was given (Moq cannot take a span).</summary>
    private sealed class FakeVerifier : IPaddleSignatureVerifier
    {
        public PaddleSignatureCheck Answer { get; set; } = PaddleSignatureCheck.Valid;

        public string? Header { get; private set; }

        public byte[]? Body { get; private set; }

        public PaddleSignatureCheck Verify(string? signatureHeader, ReadOnlySpan<byte> rawBody)
        {
            Header = signatureHeader;
            Body = rawBody.ToArray();

            return Answer;
        }
    }

    [UnitFact]
    public async Task GivenAValidNotification_WhenHandled_ThenItIsRecordedOnceWithItsIdentifiersAndTheClock()
    {
        // Arrange
        SignatureIs(PaddleSignatureCheck.Valid);

        // Act
        var output = await CreateHandler().HandleAsync(CommandFor(Notification()));

        // Assert
        Assert.True(output.Success);
        Assert.Equal(PaddleNotificationMessages.Recorded, Assert.Single(output.Messages));
        var recorded = Assert.Single(_notifications.Query());
        Assert.Equal("ntf_01", recorded.NotificationId);
        Assert.Equal("subscription.created", recorded.EventType);
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 11, 59, 58, TimeSpan.Zero).AddTicks(1234560), recorded.OccurredAt);
        Assert.Equal(s_now, recorded.ProcessedAt);
    }

    [UnitFact]
    public async Task GivenANotificationAlreadyRecorded_WhenHandledAgain_ThenItSucceedsWithoutASecondRecord()
    {
        // Arrange
        SignatureIs(PaddleSignatureCheck.Valid);
        var handler = CreateHandler();
        await handler.HandleAsync(CommandFor(Notification()));

        // Act
        var output = await handler.HandleAsync(CommandFor(Notification()));

        // Assert
        Assert.True(output.Success);
        Assert.Equal(PaddleNotificationMessages.AlreadyRecorded, Assert.Single(output.Messages));
        Assert.Single(_notifications.Query());
    }

    [UnitTheory]
    [InlineData(PaddleSignatureCheck.Missing)]
    [InlineData(PaddleSignatureCheck.Malformed)]
    [InlineData(PaddleSignatureCheck.Mismatch)]
    [InlineData(PaddleSignatureCheck.Stale)]
    public async Task GivenASignatureThatDoesNotVerify_WhenHandled_ThenItIsRefusedAndNothingIsRecorded(
        PaddleSignatureCheck check)
    {
        // Arrange
        SignatureIs(check);

        // Act
        var output = await CreateHandler().HandleAsync(CommandFor(Notification()));

        // Assert
        Assert.False(output.Success);
        Assert.Equal(PaddleNotificationMessages.SignatureRejected, Assert.Single(output.Errors));
        Assert.Empty(_notifications.Query());
    }

    [UnitFact]
    public async Task GivenAnUnreadableBodyWithABadSignature_WhenHandled_ThenTheSignatureIsWhatIsRefused()
    {
        // Arrange
        SignatureIs(PaddleSignatureCheck.Mismatch);

        // Act
        var output = await CreateHandler().HandleAsync(CommandFor("not json at all"));

        // Assert
        Assert.Equal(PaddleNotificationMessages.SignatureRejected, Assert.Single(output.Errors));
    }

    [UnitFact]
    public async Task GivenAVerifiedNotification_WhenHandled_ThenTheVerifierIsGivenTheExactBytesAndHeader()
    {
        // Arrange
        var body = Notification();
        SignatureIs(PaddleSignatureCheck.Valid);

        // Act
        await CreateHandler().HandleAsync(CommandFor(body));

        // Assert
        Assert.Equal(Signature, _verifier.Header);
        Assert.Equal(Encoding.UTF8.GetBytes(body), _verifier.Body);
    }

    [UnitTheory]
    [InlineData("not json at all")]
    [InlineData("[1,2,3]")]
    [InlineData("""{"event_type":"subscription.created","occurred_at":"2026-12-03T11:59:58Z"}""")]
    [InlineData("""{"notification_id":"ntf_01","occurred_at":"2026-12-03T11:59:58Z"}""")]
    [InlineData("""{"notification_id":"ntf_01","event_type":"subscription.created"}""")]
    [InlineData("""{"notification_id":"ntf_01","event_type":"subscription.created","occurred_at":"yesterday"}""")]
    [InlineData("""{"notification_id":42,"event_type":"subscription.created","occurred_at":"2026-12-03T11:59:58Z"}""")]
    [InlineData("""{"notification_id":"  ","event_type":"subscription.created","occurred_at":"2026-12-03T11:59:58Z"}""")]
    public async Task GivenASignedBodyWithoutTheFieldsItNeeds_WhenHandled_ThenItIsRefusedAsMalformed(string body)
    {
        // Arrange
        SignatureIs(PaddleSignatureCheck.Valid);

        // Act
        var output = await CreateHandler().HandleAsync(CommandFor(body));

        // Assert
        Assert.Equal(PaddleNotificationMessages.Malformed, Assert.Single(output.Errors));
        Assert.Empty(_notifications.Query());
    }

    [UnitFact]
    public async Task GivenAnIdentifierLongerThanPaddleUses_WhenHandled_ThenItIsRefusedAsMalformed()
    {
        // Arrange
        SignatureIs(PaddleSignatureCheck.Valid);

        // Act
        var output = await CreateHandler().HandleAsync(CommandFor(Notification(id: new string('n', 201))));

        // Assert
        Assert.Equal(PaddleNotificationMessages.Malformed, Assert.Single(output.Errors));
    }

    [UnitFact]
    public async Task GivenARaceTheOtherDeliveryWon_WhenTheInsertHitsTheUniqueIndex_ThenItSucceedsAsAlreadyRecorded()
    {
        // Arrange
        SignatureIs(PaddleSignatureCheck.Valid);
        var repository = RepositoryWhoseInsertFailsWith(RelationalErrors.UniqueViolationMessage);

        // Act
        var output = await CreateHandler(repository).HandleAsync(CommandFor(Notification()));

        // Assert
        Assert.True(output.Success);
        Assert.Equal(PaddleNotificationMessages.AlreadyRecorded, Assert.Single(output.Messages));
    }

    [UnitFact]
    public async Task GivenTheDatabaseFails_WhenTheNotificationIsInserted_ThenItIsNotRecordedAndPaddleIsToldToRetry()
    {
        // Arrange
        SignatureIs(PaddleSignatureCheck.Valid);
        var repository = RepositoryWhoseInsertFailsWith("The database is unavailable.");

        // Act
        var output = await CreateHandler(repository).HandleAsync(CommandFor(Notification()));

        // Assert
        Assert.False(output.Success);
        Assert.Equal(PaddleNotificationMessages.NotRecorded, Assert.Single(output.Errors));
    }

    private static IAsyncRepository<PaddleNotification, long> RepositoryWhoseInsertFailsWith(string error)
    {
        var empty = new AsyncFakeRepository<PaddleNotification, long>();
        var repository = new Mock<IAsyncRepository<PaddleNotification, long>>();
        repository.Setup(r => r.Query()).Returns(empty.Query);
        repository.Setup(r => r.CreateAsync(It.IsAny<PaddleNotification>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DataOutput<long>.New.WithError(error));

        return repository.Object;
    }
}
