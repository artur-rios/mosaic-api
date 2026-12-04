using System.Globalization;
using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mosaic.Command.Handlers;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Sessions;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Mosaic.Shared.Security;
using ArturRios.Output;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Microsoft.Extensions.Logging;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Handlers;

public class RenewSessionCommandHandlerTests
{
    private const string CurrentToken = "current-renewal-token-value-0123456789abcdef";
    private const string UsedToken = "used-renewal-token-value-0123456789abcdefghij";

    private static readonly DateTimeOffset s_signedInAt = SignInTestBed.Now.AddDays(-3);

    private readonly SignInTestBed _bed = new();
    private readonly AsyncFakeRepository<DeviceSession, long> _sessions = new();
    private readonly Mock<IIdentityStatusChecker> _identities = new(MockBehavior.Strict);

    public RenewSessionCommandHandlerTests() => IdentityIs(IdentityStatus.Active);

    private RenewSessionCommandHandler Handler(IAsyncRepository<DeviceSession, long>? sessions = null) =>
        new(sessions ?? _sessions, _identities.Object, _bed.Limiter.Object, _bed.RenewalTokens.Object,
            _bed.AccessTokens.Object, _bed.Clock, _bed.Logger<RenewSessionCommandHandler>());

    private static string BudgetOf(DeviceSession session) => session.Id.ToString(CultureInfo.InvariantCulture);

    private void IdentityIs(IdentityStatus status) =>
        _identities.Setup(x => x.CheckAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(status);

    /// <summary>A signed-in device whose session holds <see cref="CurrentToken" />, renewed from <see cref="UsedToken" />.</summary>
    private async Task<DeviceSession> SignedInAsync(DeviceKind kind = DeviceKind.Full, DateTimeOffset? expiresAt = null)
    {
        var key = Enumerable.Repeat((byte)5, DeviceRegistration.PublicKeyLength).ToArray();
        var registration = new DeviceRegistration("Laptop", DevicePlatform.Linux, DeviceClient.Cli, kind, key, key);
        var account = Account.Open(SignInTestBed.Person, s_signedInAt);
        var device = account.SignInDevice(registration,
            new RenewalGrant(RenewalTokens.HashOf(UsedToken), s_signedInAt.AddDays(30)), s_signedInAt);
        device.Session.Renew(
            new RenewalGrant(RenewalTokens.HashOf(CurrentToken), expiresAt ?? s_signedInAt.AddDays(31)), s_signedInAt);

        await _sessions.CreateAsync(device.Session, TestContext.Current.CancellationToken);

        return device.Session;
    }

    private static RenewSessionCommand Command(string? token = CurrentToken) => new() { RenewalToken = token };

    private void IdentityWasNotChecked() =>
        _identities.Verify(x => x.CheckAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);

    private void NothingSecretWasLogged()
    {
        _bed.NothingSecretWasLogged();

        foreach (var entry in _bed.Logs.Entries)
        {
            Assert.DoesNotContain(CurrentToken, entry.ToString());
            Assert.DoesNotContain(UsedToken, entry.ToString());
        }
    }

    private static void IsEnded(DataOutput<Output.RenewSessionCommandOutput?> output)
    {
        Assert.False(output.Success);
        Assert.Equal([IdentityMessages.SessionEnded], output.Errors);
        Assert.Null(output.Data);
    }

    [UnitTheory]
    [InlineData(IdentityStatus.Active)]
    [InlineData(IdentityStatus.NotChecked)]
    public async Task GivenTheCurrentRenewalToken_WhenTheSessionIsRenewed_ThenNewTokensAreIssuedAndTheUsedOneIsRemembered(
        IdentityStatus status)
    {
        // Arrange
        IdentityIs(status);
        var session = await SignedInAsync(DeviceKind.Agent);
        DeviceSessionIdentity? issuedFor = null;
        _bed.AccessTokens.Setup(x => x.Issue(It.IsAny<DeviceSessionIdentity>()))
            .Callback<DeviceSessionIdentity>(identity => issuedFor = identity)
            .Returns(SignInTestBed.Access);

        // Act
        var output = await Handler().HandleAsync(Command($" {CurrentToken} "));

        // Assert
        Assert.True(output.Success);
        Assert.Equal([IdentityMessages.SessionRenewed], output.Messages);
        var data = output.Data!;
        Assert.Equal(session.Device.Account.PublicId, data.AccountId);
        Assert.Equal(session.Device.PublicId, data.DeviceId);
        Assert.Equal(SignInTestBed.Access.Token, data.AccessToken);
        Assert.Equal(SignInTestBed.Access.ExpiresAt, data.AccessTokenExpiresAt);
        Assert.Equal(SignInTestBed.Renewal.Token, data.RenewalToken);
        Assert.Equal(SignInTestBed.Renewal.ExpiresAt, data.RenewalTokenExpiresAt);
        Assert.Equal(new DeviceSessionIdentity(session.Device.Account.PublicId, session.Device.PublicId, DeviceKind.Agent),
            issuedFor);

        var stored = Assert.Single(_sessions.Query());
        Assert.Equal(SignInTestBed.Renewal.Hash, stored.RenewalTokenHash);
        Assert.Equal(RenewalTokens.HashOf(CurrentToken), stored.PreviousRenewalTokenHash);
        Assert.Equal(SignInTestBed.Renewal.ExpiresAt, stored.RenewalExpiresAt);
        Assert.Equal(SignInTestBed.Now, stored.Device.LastActiveAt);
        Assert.False(stored.IsEnded);
        _identities.Verify(x => x.CheckAsync(SignInTestBed.Person, It.IsAny<CancellationToken>()), Times.Once);
        _bed.Limiter.Verify(x => x.TryAcquire(RateLimitScopes.SessionRenewal, BudgetOf(session)), Times.Once);
        NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenASessionThatSpentItsRenewalBudget_WhenItRenewsAgain_ThenItIs429WithItsWindowAndTheSessionIsKept()
    {
        // Arrange
        var session = await SignedInAsync();
        _bed.Limiter.Setup(x => x.TryAcquire(RateLimitScopes.SessionRenewal, BudgetOf(session))).Returns(false);
        _bed.Limiter.Setup(x => x.WindowOf(RateLimitScopes.SessionRenewal)).Returns(TimeSpan.FromSeconds(60));

        // Act
        var output = await Handler().HandleAsync(Command());

        // Assert
        Assert.False(output.Success);
        Assert.Equal([IdentityMessages.TooManyAttempts], output.Errors);
        Assert.Equal(TimeSpan.FromSeconds(60), Assert.IsAssignableFrom<IRateLimitedOutput>(output).RetryAfter);
        var stored = Assert.Single(_sessions.Query());
        Assert.Equal(RenewalTokens.HashOf(CurrentToken), stored.RenewalTokenHash);
        Assert.False(stored.IsEnded);
        IdentityWasNotChecked();
        _bed.RenewalTokens.Verify(x => x.Issue(), Times.Never);
        NothingSecretWasLogged();
    }

    [UnitTheory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task GivenNoRenewalToken_WhenTheSessionIsRenewed_ThenItHasEndedWithoutAnythingBeingRead(string? token)
    {
        // Arrange
        var session = await SignedInAsync();

        // Act
        var output = await Handler().HandleAsync(Command(token));

        // Assert
        IsEnded(output);
        Assert.False(session.IsEnded);
        IdentityWasNotChecked();
    }

    [UnitFact]
    public async Task GivenATokenLongerThanAnyIssued_WhenTheSessionIsRenewed_ThenItHasEndedAsForAnUnknownToken()
    {
        // Arrange
        await SignedInAsync();

        // Act
        var output = await Handler().HandleAsync(Command(new string('a', 513)));

        // Assert
        IsEnded(output);
        IdentityWasNotChecked();
    }

    [UnitFact]
    public async Task GivenAnUnknownRenewalToken_WhenTheSessionIsRenewed_ThenItIsRefusedAndNoSessionChanges()
    {
        // Arrange
        var session = await SignedInAsync();

        // Act
        var output = await Handler().HandleAsync(Command("a-token-nobody-was-ever-given-0123456789abc"));

        // Assert
        IsEnded(output);
        Assert.False(session.IsEnded);
        Assert.Equal(RenewalTokens.HashOf(CurrentToken), session.RenewalTokenHash);
        IdentityWasNotChecked();
        NothingSecretWasLogged();
        _bed.Limiter.Verify(x => x.TryAcquire(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [UnitFact]
    public async Task GivenAnAlreadyUsedRenewalToken_WhenTheSessionIsRenewed_ThenTheSessionEnds_AF01()
    {
        // Arrange
        var session = await SignedInAsync();

        // Act
        var output = await Handler().HandleAsync(Command(UsedToken));

        // Assert
        IsEnded(output);
        Assert.Equal(SignInTestBed.Now, session.EndedAt);
        Assert.Equal(RenewalTokens.HashOf(CurrentToken), session.RenewalTokenHash);
        IdentityWasNotChecked();
        Assert.Contains(_bed.Logs.Entries, entry => entry.Level == LogLevel.Warning);
        NothingSecretWasLogged();
    }

    [UnitTheory]
    [InlineData(0)]
    [InlineData(-60)]
    public async Task GivenAnExpiredRenewalToken_WhenTheSessionIsRenewed_ThenTheSessionEnds_AF01(int secondsFromNow)
    {
        // Arrange
        var session = await SignedInAsync(expiresAt: SignInTestBed.Now.AddSeconds(secondsFromNow));

        // Act
        var output = await Handler().HandleAsync(Command());

        // Assert
        IsEnded(output);
        Assert.Equal(SignInTestBed.Now, session.EndedAt);
        IdentityWasNotChecked();
    }

    [UnitFact]
    public async Task GivenAnEndedSession_WhenItsCurrentTokenIsPresented_ThenItStaysEndedFromWhenItEnded()
    {
        // Arrange
        var session = await SignedInAsync();
        var endedAt = SignInTestBed.Now.AddDays(-1);
        session.End(endedAt);

        // Act
        var output = await Handler().HandleAsync(Command());

        // Assert
        IsEnded(output);
        Assert.Equal(endedAt, session.EndedAt);
        IdentityWasNotChecked();
    }

    [UnitFact]
    public async Task GivenHeimdallReportingTheIdentityGone_WhenTheSessionIsRenewed_ThenTheSessionEnds_AF02()
    {
        // Arrange
        IdentityIs(IdentityStatus.Gone);
        var session = await SignedInAsync();

        // Act
        var output = await Handler().HandleAsync(Command());

        // Assert
        IsEnded(output);
        Assert.Equal(SignInTestBed.Now, session.EndedAt);
        Assert.Equal(RenewalTokens.HashOf(CurrentToken), session.RenewalTokenHash);
        _bed.AccessTokens.Verify(x => x.Issue(It.IsAny<DeviceSessionIdentity>()), Times.Never);
        NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenHeimdallUnavailable_WhenTheSessionIsRenewed_ThenItIsUnavailableAndTheSessionIsKept_AF03()
    {
        // Arrange
        IdentityIs(IdentityStatus.Unavailable);
        var session = await SignedInAsync();

        // Act
        var output = await Handler().HandleAsync(Command());

        // Assert
        Assert.False(output.Success);
        Assert.Equal([IdentityMessages.RenewalUnavailable], output.Errors);
        Assert.False(session.IsEnded);
        Assert.Equal(RenewalTokens.HashOf(CurrentToken), session.RenewalTokenHash);
        Assert.Equal(s_signedInAt, session.Device.LastActiveAt);
        NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenAnotherRenewalWithTheSameTokenSavedFirst_WhenThisOneSaves_ThenTheSessionEndsAsForAReusedToken()
    {
        // Arrange
        await SignedInAsync();
        var sessions = new FailingUpdates(_sessions, RelationalErrors.ConcurrencyMessage, failures: 1);

        // Act
        var output = await Handler(sessions).HandleAsync(Command());

        // Assert
        IsEnded(output);
        Assert.True(Assert.Single(_sessions.Query()).IsEnded);
        Assert.Equal(2, sessions.Updates);
        NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenTheRenewalCannotBeSaved_WhenTheSessionIsRenewed_ThenItIsUnavailableAndTheFailureIsLogged()
    {
        // Arrange
        await SignedInAsync();
        var sessions = new FailingUpdates(_sessions, RelationalErrors.TransientMessage, failures: 1);

        // Act
        var output = await Handler(sessions).HandleAsync(Command());

        // Assert
        Assert.Equal([IdentityMessages.RenewalUnavailable], output.Errors);
        Assert.Contains(_bed.Logs.Entries, entry => entry.Level == LogLevel.Error);
        NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenEndingTheSessionKeepsConflicting_WhenAUsedTokenIsPresented_ThenItIsStillRefusedAndTheFailureLogged()
    {
        // Arrange
        await SignedInAsync();
        var sessions = new FailingUpdates(_sessions, RelationalErrors.ConcurrencyMessage, failures: int.MaxValue);

        // Act
        var output = await Handler(sessions).HandleAsync(Command(UsedToken));

        // Assert
        IsEnded(output);
        Assert.Equal(RenewSessionCommandHandler.EndAttempts, sessions.Updates);
        Assert.Contains(_bed.Logs.Entries, entry => entry.Level == LogLevel.Error);
    }

    [UnitFact]
    public async Task GivenTheSessionDisappearsWhileItIsEnded_WhenAUsedTokenIsPresented_ThenItIsRefused()
    {
        // Arrange
        var session = await SignedInAsync();
        var sessions = new FailingUpdates(_sessions, RelationalErrors.ConcurrencyMessage, failures: 1,
            onFailure: () => _sessions.DeleteAsync(session).GetAwaiter().GetResult());

        // Act
        var output = await Handler(sessions).HandleAsync(Command(UsedToken));

        // Assert
        IsEnded(output);
        Assert.Empty(_sessions.Query());
    }

    /// <summary>The fake repository, with its first <c>failures</c> updates refused with <c>error</c>.</summary>
    private sealed class FailingUpdates(
        AsyncFakeRepository<DeviceSession, long> inner,
        string error,
        int failures,
        Action? onFailure = null) : IAsyncRepository<DeviceSession, long>
    {
        public int Updates { get; private set; }

        public async Task<DataOutput<DeviceSession>> UpdateAsync(DeviceSession entity, CancellationToken ct = default)
        {
            Updates++;

            if (Updates > failures)
            {
                return await inner.UpdateAsync(entity, ct);
            }

            onFailure?.Invoke();

            return DataOutput<DeviceSession>.New.WithError(error);
        }

        public IQueryable<DeviceSession> Query() => inner.Query();

        public Task<DataOutput<IEnumerable<DeviceSession>>> GetAllAsync(CancellationToken ct = default) =>
            inner.GetAllAsync(ct);

        public Task<DataOutput<DeviceSession?>> GetByIdAsync(long id, CancellationToken ct = default) =>
            inner.GetByIdAsync(id, ct);

        public Task<DataOutput<long>> CreateAsync(DeviceSession entity, CancellationToken ct = default) =>
            inner.CreateAsync(entity, ct);

        public Task<DataOutput<IEnumerable<long>>> CreateRangeAsync(IEnumerable<DeviceSession> entities,
            CancellationToken ct = default) => inner.CreateRangeAsync(entities, ct);

        public Task<DataOutput<IEnumerable<DeviceSession>>> UpdateRangeAsync(IEnumerable<DeviceSession> entities,
            CancellationToken ct = default) => inner.UpdateRangeAsync(entities, ct);

        public Task<DataOutput<long>> DeleteAsync(DeviceSession entity, CancellationToken ct = default) =>
            inner.DeleteAsync(entity, ct);

        public Task<DataOutput<IEnumerable<long>>> DeleteRangeAsync(IEnumerable<long> ids, CancellationToken ct = default) =>
            inner.DeleteRangeAsync(ids, ct);
    }
}
