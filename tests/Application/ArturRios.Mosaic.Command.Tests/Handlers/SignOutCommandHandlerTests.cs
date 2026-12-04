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
using ArturRios.Output;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Microsoft.Extensions.Logging;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Handlers;

public class SignOutCommandHandlerTests
{
    private const string CurrentToken = "current-renewal-token-value-0123456789abcdef";

    private static readonly DateTimeOffset s_signedInAt = SignInTestBed.Now.AddDays(-3);

    private readonly SignInTestBed _bed = new();
    private readonly AsyncFakeRepository<DeviceSession, long> _sessions = new();
    private readonly Mock<IGoogleSignOutRelay> _googleSignOut = new(MockBehavior.Strict);

    public SignOutCommandHandlerTests() =>
        _googleSignOut.Setup(x => x.RelayAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

    private SignOutCommandHandler Handler(IAsyncRepository<DeviceSession, long>? sessions = null) =>
        new(sessions ?? _sessions, _googleSignOut.Object, _bed.Clock, _bed.Logger<SignOutCommandHandler>());

    /// <summary>A signed-in device of an account of <see cref="SignInTestBed.Person" />, its session holding <see cref="CurrentToken" />.</summary>
    private async Task<DeviceSession> SignedInAsync(DeviceKind kind = DeviceKind.Full, Guid? identityId = null)
    {
        var key = Enumerable.Repeat((byte)5, DeviceRegistration.PublicKeyLength).ToArray();
        var registration = new DeviceRegistration("Laptop", DevicePlatform.Linux, DeviceClient.Cli, kind, key, key);
        var account = Account.Open(identityId ?? SignInTestBed.Person, s_signedInAt);
        var device = account.SignInDevice(registration,
            new RenewalGrant(RenewalTokens.HashOf(CurrentToken), s_signedInAt.AddDays(30)), s_signedInAt);

        await _sessions.CreateAsync(device.Session, TestContext.Current.CancellationToken);

        return device.Session;
    }

    private static SignOutCommand CommandFor(DeviceSession session) => new()
    {
        AccountId = session.Device.Account.PublicId,
        DeviceId = session.Device.PublicId
    };

    private void NothingWasRelayed() =>
        _googleSignOut.Verify(x => x.RelayAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);

    private void NothingSecretWasLogged()
    {
        _bed.NothingSecretWasLogged();

        foreach (var entry in _bed.Logs.Entries)
        {
            Assert.DoesNotContain(CurrentToken, entry.ToString());
        }
    }

    private static void IsSignedOut(DataOutput<Output.SignOutCommandOutput?> output)
    {
        Assert.True(output.Success);
        Assert.Equal([IdentityMessages.SignedOut], output.Messages);
    }

    [UnitTheory]
    [InlineData(DeviceKind.Full)]
    [InlineData(DeviceKind.Agent)]
    public async Task GivenASignedInDevice_WhenItSignsOut_ThenItsSessionEndsAndTheSignOutIsRelayedForItsIdentity(
        DeviceKind kind)
    {
        // Arrange
        var session = await SignedInAsync(kind);

        // Act
        var output = await Handler().HandleAsync(CommandFor(session));

        // Assert
        IsSignedOut(output);
        var stored = Assert.Single(_sessions.Query());
        Assert.Equal(SignInTestBed.Now, stored.EndedAt);
        Assert.Equal(RenewalTokens.HashOf(CurrentToken), stored.RenewalTokenHash);
        _googleSignOut.Verify(x => x.RelayAsync(SignInTestBed.Person, It.IsAny<CancellationToken>()), Times.Once);
        NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenTwoDevicesOfOneAccount_WhenOneSignsOut_ThenOnlyItsSessionEnds()
    {
        // Arrange
        var signingOut = await SignedInAsync();
        var key = Enumerable.Repeat((byte)7, DeviceRegistration.PublicKeyLength).ToArray();
        var other = signingOut.Device.Account.SignInDevice(
            new DeviceRegistration("Phone", DevicePlatform.Android, DeviceClient.App, DeviceKind.Full, key, key),
            new RenewalGrant(RenewalTokens.HashOf("other-renewal-token-value-0123456789abcdef"),
                s_signedInAt.AddDays(30)), s_signedInAt);
        await _sessions.CreateAsync(other.Session, TestContext.Current.CancellationToken);

        // Act
        var output = await Handler().HandleAsync(CommandFor(signingOut));

        // Assert
        IsSignedOut(output);
        Assert.True(signingOut.IsEnded);
        Assert.False(other.Session.IsEnded);
    }

    [UnitFact]
    public async Task GivenADeviceIdOfAnotherAccount_WhenItSignsOut_ThenNoSessionEndsAndItReadsAsEnded()
    {
        // Arrange
        var session = await SignedInAsync();
        var command = new SignOutCommand { AccountId = Guid.NewGuid(), DeviceId = session.Device.PublicId };

        // Act
        var output = await Handler().HandleAsync(command);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([IdentityMessages.SessionEnded], output.Errors);
        Assert.False(session.IsEnded);
        NothingWasRelayed();
    }

    [UnitFact]
    public async Task GivenASessionThatAlreadyEnded_WhenItSignsOutAgain_ThenItIsSignedOutAsBeforeWithoutRelayingAgain()
    {
        // Arrange
        var session = await SignedInAsync();
        var endedAt = SignInTestBed.Now.AddMinutes(-1);
        session.End(endedAt);

        // Act
        var output = await Handler().HandleAsync(CommandFor(session));

        // Assert
        IsSignedOut(output);
        Assert.Equal(endedAt, session.EndedAt);
        NothingWasRelayed();
    }

    [UnitFact]
    public async Task GivenARenewalSavedWhileTheSessionIsEnded_WhenItSignsOut_ThenTheSessionIsReadAgainAndEnded()
    {
        // Arrange
        var session = await SignedInAsync();
        // The refused write never reached the row: the session read again has not ended.
        var sessions = new FailingSessionUpdates(_sessions, RelationalErrors.ConcurrencyMessage, failures: 1,
            onFailure: () => session.EndedAt = null);

        // Act
        var output = await Handler(sessions).HandleAsync(CommandFor(session));

        // Assert
        IsSignedOut(output);
        Assert.Equal(2, sessions.Updates);
        Assert.True(Assert.Single(_sessions.Query()).IsEnded);
        _googleSignOut.Verify(x => x.RelayAsync(SignInTestBed.Person, It.IsAny<CancellationToken>()), Times.Once);
    }

    [UnitFact]
    public async Task GivenTheSessionKeepsChanging_WhenItSignsOut_ThenItIsUnavailableAndTheFailureIsLogged()
    {
        // Arrange
        var session = await SignedInAsync();
        var sessions = new FailingSessionUpdates(_sessions, RelationalErrors.ConcurrencyMessage, failures: int.MaxValue,
            onFailure: () => session.EndedAt = null);

        // Act
        var output = await Handler(sessions).HandleAsync(CommandFor(session));

        // Assert
        Assert.False(output.Success);
        Assert.Equal([IdentityMessages.SignOutUnavailable], output.Errors);
        Assert.Equal(SignOutCommandHandler.EndAttempts, sessions.Updates);
        Assert.Contains(_bed.Logs.Entries, entry => entry.Level == LogLevel.Error);
        NothingWasRelayed();
    }

    [UnitFact]
    public async Task GivenTheEndCannotBeSaved_WhenItSignsOut_ThenItIsUnavailableAndNothingIsRelayed()
    {
        // Arrange
        var session = await SignedInAsync();
        var sessions = new FailingSessionUpdates(_sessions, RelationalErrors.TransientMessage, failures: 1);

        // Act
        var output = await Handler(sessions).HandleAsync(CommandFor(session));

        // Assert
        Assert.Equal([IdentityMessages.SignOutUnavailable], output.Errors);
        Assert.Equal(1, sessions.Updates);
        Assert.Contains(_bed.Logs.Entries, entry => entry.Level == LogLevel.Error);
        NothingWasRelayed();
        NothingSecretWasLogged();
    }

    [UnitFact]
    public async Task GivenTheSessionDisappearsWhileItIsEnded_WhenItSignsOut_ThenItReadsAsEnded()
    {
        // Arrange
        var session = await SignedInAsync();
        var sessions = new FailingSessionUpdates(_sessions, RelationalErrors.ConcurrencyMessage, failures: 1,
            onFailure: () => _sessions.DeleteAsync(session).GetAwaiter().GetResult());

        // Act
        var output = await Handler(sessions).HandleAsync(CommandFor(session));

        // Assert
        Assert.Equal([IdentityMessages.SessionEnded], output.Errors);
        NothingWasRelayed();
    }

    [UnitFact]
    public async Task GivenTheRelayFails_WhenADeviceSignsOut_ThenItIsStillSignedOutAndTheFailureIsLoggedWithoutDetails()
    {
        // Arrange
        var session = await SignedInAsync();
        _googleSignOut.Setup(x => x.RelayAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException($"Heimdall refused {CurrentToken}"));

        // Act
        var output = await Handler().HandleAsync(CommandFor(session));

        // Assert
        IsSignedOut(output);
        Assert.True(session.IsEnded);
        Assert.Contains(_bed.Logs.Entries, entry => entry.Level == LogLevel.Warning);
        NothingSecretWasLogged();
    }
}
