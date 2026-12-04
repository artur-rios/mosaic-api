using ArturRios.Mosaic.Query.Handlers;
using ArturRios.Mosaic.Query.Input;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Util.Test.Attributes;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ArturRios.Mosaic.Query.Tests.Handlers;

public class CheckInvitationQueryHandlerTests
{
    private const string Code = "ABCD-EFGH-IJKL";

    private readonly Mock<IHeimdallClient> _heimdall = new(MockBehavior.Strict);

    private CheckInvitationQueryHandler Handler() =>
        new(_heimdall.Object, NullLogger<CheckInvitationQueryHandler>.Instance);

    private void HeimdallAnswers(HeimdallResult<HeimdallAnswer<HeimdallInvitationCheck>> result) =>
        _heimdall.Setup(x => x.CheckInvitationAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);

    private static HeimdallResult<HeimdallAnswer<HeimdallInvitationCheck>> Answer(int status, bool? valid,
        TimeSpan? retryAfter = null) =>
        HeimdallResult<HeimdallAnswer<HeimdallInvitationCheck>>.Answer(status,
            new HeimdallAnswer<HeimdallInvitationCheck>(valid is { } v ? new HeimdallInvitationCheck(v) : null),
            retryAfter);

    [UnitTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivenHeimdallAnswers_WhenACodeIsChecked_ThenOnlyWhetherItIsValidIsReported(bool valid)
    {
        // Arrange
        HeimdallAnswers(Answer(200, valid));

        // Act
        var output = await Handler().HandleAsync(new CheckInvitationQuery { Code = $"  {Code} " });

        // Assert
        Assert.True(output.Success);
        Assert.Equal(valid, output.Data!.Valid);
        Assert.Equal([IdentityMessages.InvitationChecked], output.Messages);
        _heimdall.Verify(x => x.CheckInvitationAsync(Code, It.IsAny<CancellationToken>()), Times.Once);
    }

    [UnitTheory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task GivenNoCode_WhenChecked_ThenItIsNotValidAndHeimdallIsNotAsked(string? code)
    {
        // Act
        var output = await Handler().HandleAsync(new CheckInvitationQuery { Code = code });

        // Assert
        Assert.True(output.Success);
        Assert.False(output.Data!.Valid);
    }

    [UnitFact]
    public async Task GivenACodeLongerThanAnyInvitation_WhenChecked_ThenItIsNotValidAndHeimdallIsNotAsked()
    {
        // Act
        var output = await Handler().HandleAsync(new CheckInvitationQuery
        {
            Code = new string('A', CheckInvitationQueryHandler.MaximumCodeLength + 1)
        });

        // Assert
        Assert.False(output.Data!.Valid);
    }

    [UnitFact]
    public async Task GivenHeimdallRefusesForTooManyAttempts_WhenChecked_ThenTheCallerIsAskedToWaitAsLongAsHeimdallSaid()
    {
        // Arrange
        HeimdallAnswers(Answer(429, null, TimeSpan.FromSeconds(42)));

        // Act
        var output = await Handler().HandleAsync(new CheckInvitationQuery { Code = Code });

        // Assert
        Assert.Equal([IdentityMessages.TooManyAttempts], output.Errors);
        Assert.Equal(TimeSpan.FromSeconds(42), Assert.IsAssignableFrom<IRateLimitedOutput>(output).RetryAfter);
    }

    [UnitFact]
    public async Task GivenHeimdallRefusesWithoutSayingHowLong_WhenChecked_ThenTheCallerIsAskedToWaitAMinute()
    {
        // Arrange
        HeimdallAnswers(Answer(429, null));

        // Act
        var output = await Handler().HandleAsync(new CheckInvitationQuery { Code = Code });

        // Assert
        Assert.Equal(TimeSpan.FromMinutes(1), Assert.IsAssignableFrom<IRateLimitedOutput>(output).RetryAfter);
    }

    public static TheoryData<string, HeimdallResult<HeimdallAnswer<HeimdallInvitationCheck>>> Unusable() => new()
    {
        { "unreachable", HeimdallResult<HeimdallAnswer<HeimdallInvitationCheck>>.Failed(HeimdallFailure.Unavailable) },
        { "unexpected", HeimdallResult<HeimdallAnswer<HeimdallInvitationCheck>>.Failed(HeimdallFailure.UnexpectedResponse) },
        { "a 400", Answer(400, null) },
        { "a 200 without data", Answer(200, null) },
        { "a 200 without a body", HeimdallResult<HeimdallAnswer<HeimdallInvitationCheck>>.Answer(200, null) }
    };

    [UnitTheory]
    [MemberData(nameof(Unusable))]
    public async Task GivenHeimdallUnavailableOrAnsweringUnexpectedly_WhenChecked_ThenTheCheckIsUnavailable(string why,
        HeimdallResult<HeimdallAnswer<HeimdallInvitationCheck>> result)
    {
        // Arrange
        HeimdallAnswers(result);

        // Act
        var output = await Handler().HandleAsync(new CheckInvitationQuery { Code = Code });

        // Assert
        Assert.False(output.Success, why);
        Assert.Equal([IdentityMessages.InvitationCheckUnavailable], output.Errors);
        Assert.Null(output.Data);
    }
}
