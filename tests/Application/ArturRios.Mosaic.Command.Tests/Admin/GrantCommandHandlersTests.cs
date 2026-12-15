using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mosaic.Command.Admin;
using ArturRios.Mosaic.Command.Handlers;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Accounts;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Output;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Admin;

public class GrantCommandHandlersTests
{
    private const string TargetEmail = "Grace.Hopper@Example.com";

    private static readonly DateTimeOffset s_now = SignInTestBed.Now;

    private readonly SignInTestBed _bed = new();
    private readonly AsyncFakeRepository<Subscription, long> _subscriptions = new();
    private readonly RecordingUnitOfWork _unitOfWork = new();
    private readonly Mock<ILiveConnections> _live = new();
    private readonly Mock<ISubscriptionCanceller> _canceller = new(MockBehavior.Strict);
    private readonly Account _owner;
    private readonly Account _target;

    public GrantCommandHandlersTests()
    {
        _bed.TokenReads(HeimdallTokenReading.Trusted(new HeimdallIdentity(SignInTestBed.Person, HeimdallRole.ScopeAdmin)));
        _owner = AccountOf(SignInTestBed.Person, SignInCommands.Email);
        _target = AccountOf(Guid.NewGuid(), TargetEmail);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private Account AccountOf(Guid identity, string? email)
    {
        var account = Account.Open(identity, s_now.AddDays(-30));
        account.RefreshIdentity("Someone", email);
        _bed.Accounts.CreateAsync(account, Token).GetAwaiter().GetResult();

        return account;
    }

    private OwnerCommandServices Services(bool payments = true,
        ArturRios.Data.Relational.Core.Interfaces.IAsyncRepository<Subscription, long>? subscriptions = null) =>
        new(new AccountLimits(payments, null), _bed.Accounts, subscriptions ?? _subscriptions, _unitOfWork,
            new OwnerCheck(_bed.Heimdall.Object, _bed.Tokens.Object, _bed.Logger<OwnerCheck>()), _live.Object,
            _bed.Limiter.Object, SubscriptionSettings.Default, _bed.Clock);

    private GrantPlanCommandHandler Granting(bool payments = true,
        ArturRios.Data.Relational.Core.Interfaces.IAsyncRepository<Subscription, long>? subscriptions = null) =>
        new(Services(payments, subscriptions), _canceller.Object, _bed.Logger<GrantPlanCommandHandler>());

    private RemoveGrantCommandHandler Removing() => new(Services(), _bed.Logger<RemoveGrantCommandHandler>());

    private GrantPlanCommand Grant(Action<GrantPlanCommand>? change = null)
    {
        var command = new GrantPlanCommand
        {
            AccountId = _owner.PublicId,
            Email = "  grace.hopper@example.COM ",
            Plan = "SyncPlus",
            EndsAt = s_now.AddDays(90),
            Password = SignInCommands.Password
        };
        change?.Invoke(command);

        return command;
    }

    private RemoveGrantCommand Removal(Action<RemoveGrantCommand>? change = null)
    {
        var command = new RemoveGrantCommand
        {
            AccountId = _owner.PublicId,
            Email = TargetEmail,
            Password = SignInCommands.Password
        };
        change?.Invoke(command);

        return command;
    }

    private async Task<Subscription> SubscriptionAsync(Account account, SubscriptionSource source,
        SubscriptionStatus status, DateTimeOffset? endsAt, bool cancelPending = false)
    {
        var subscription = new Subscription
        {
            AccountId = account.Id,
            Source = source,
            Plan = Plan.Sync,
            Period = source == SubscriptionSource.Paddle ? BillingPeriod.Monthly : null,
            Status = status,
            PaddleSubscriptionId = source == SubscriptionSource.Paddle ? "sub_01hv8x29kz0t586xy6zn1a62ny" : null,
            CurrentPeriodEndsAt = endsAt,
            PaddleCancelPending = cancelPending,
            UpdatedAt = s_now.AddDays(-3)
        };
        await _subscriptions.CreateAsync(subscription, Token);

        return subscription;
    }

    private Subscription? SubscriptionOf(Account account) =>
        _subscriptions.Query().SingleOrDefault(x => x.AccountId == account.Id);

    private static void IsRefused<T>(DataOutput<T?> output, GrantRefusal refusal) where T : OwnerCommandOutput
    {
        Assert.False(output.Success);
        Assert.Equal([refusal.Message], output.Errors);
        Assert.Equal(refusal, output.Data!.Refusal);
    }

    private void NothingWasAnnounced() =>
        _live.Verify(x => x.SubscriptionChangedAsync(It.IsAny<Guid>(), It.IsAny<SubscriptionView>(),
            It.IsAny<CancellationToken>()), Times.Never);

    private void HeimdallWasNotAsked()
    {
        _bed.Heimdall.Verify(x => x.SignInAdminAsync(It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.Never);
        _bed.Heimdall.Verify(x => x.VerifyTwoFactorAsync(It.IsAny<HeimdallTwoFactorRequest>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    private void NothingIdentifyingWasLogged()
    {
        _bed.NothingSecretWasLogged();

        foreach (var entry in _bed.Logs.Entries.Select(entry => entry.ToString()))
        {
            Assert.DoesNotContain("grace", entry, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(_target.PublicId.ToString(), entry);
            Assert.DoesNotContain(_owner.PublicId.ToString(), entry);
        }
    }

    [UnitFact]
    public async Task GivenTheOwnerAndAnAccountWithoutASubscription_WhenAPlanIsGranted_ThenItIsActiveSavedAndAnnounced()
    {
        // Act
        var output = await Granting().HandleAsync(Grant(), Token);

        // Assert
        Assert.True(output.Success);
        Assert.Equal([AdminMessages.Granted], output.Messages);
        var subscription = SubscriptionOf(_target)!;
        Assert.Equal(SubscriptionSource.Grant, subscription.Source);
        Assert.Equal(Plan.SyncPlus, subscription.Plan);
        Assert.Equal(SubscriptionStatus.Active, subscription.Status);
        Assert.Equal(s_now.AddDays(90), subscription.CurrentPeriodEndsAt);
        Assert.Equal("None", output.Data!.Replaced);
        Assert.Equal(new SubscriptionView("Grant", "SyncPlus", null, "Active", true, s_now.AddDays(90), null, false),
            output.Data.Subscription);
        Assert.Null(output.Data.Refusal);
        Assert.Equal(1, _unitOfWork.Transactions);
        _live.Verify(x => x.SubscriptionChangedAsync(_target.PublicId, output.Data.Subscription!,
            It.IsAny<CancellationToken>()), Times.Once);
        _bed.Limiter.Verify(x => x.TryAcquire(OwnerCommandHandler<GrantPlanCommand, GrantPlanCommandOutput>.RateLimitScope,
            _owner.PublicId.ToString()), Times.Once);
        Assert.Contains(_bed.Logs.Entries, entry => entry.ToString().Contains("granted SyncPlus to an account until a date"));
        NothingIdentifyingWasLogged();
    }

    [UnitFact]
    public async Task GivenTheOwner_WhenAPlanIsGrantedToTheirOwnAccount_ThenTheirAccountHasIt()
    {
        // Act
        var output = await Granting().HandleAsync(Grant(x =>
        {
            x.Email = SignInCommands.Email;
            x.EndsAt = null;
        }), Token);

        // Assert
        Assert.True(output.Success);
        var subscription = SubscriptionOf(_owner)!;
        Assert.Equal(SubscriptionSource.Grant, subscription.Source);
        Assert.Null(subscription.CurrentPeriodEndsAt);
        Assert.Null(SubscriptionOf(_target));
        _live.Verify(x => x.SubscriptionChangedAsync(_owner.PublicId, It.IsAny<SubscriptionView>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [UnitFact]
    public async Task GivenAGrant_WhenAnotherPlanIsGranted_ThenItsPlanAndEndAreReplaced()
    {
        // Arrange
        var current = await SubscriptionAsync(_target, SubscriptionSource.Grant, SubscriptionStatus.Active,
            s_now.AddDays(5));

        // Act
        var output = await Granting().HandleAsync(Grant(x =>
        {
            x.Plan = "SyncPro";
            x.EndsAt = null;
        }), Token);

        // Assert
        Assert.True(output.Success);
        Assert.Equal("Grant", output.Data!.Replaced);
        Assert.Same(current, SubscriptionOf(_target));
        Assert.Equal(Plan.SyncPro, current.Plan);
        Assert.Null(current.CurrentPeriodEndsAt);
    }

    [UnitFact]
    public async Task GivenAnEndedPaidSubscriptionAndTheVaultDated_WhenAPlanIsGranted_ThenTheGrantReplacesItAndTheDateIsCleared()
    {
        // Arrange
        await SubscriptionAsync(_target, SubscriptionSource.Paddle, SubscriptionStatus.Ended, s_now.AddDays(-4));
        _target.VaultDeletesAt = s_now.AddDays(26);

        // Act
        var output = await Granting().HandleAsync(Grant(), Token);

        // Assert
        Assert.True(output.Success);
        Assert.Equal("Subscription", output.Data!.Replaced);
        Assert.Equal(SubscriptionSource.Grant, SubscriptionOf(_target)!.Source);
        Assert.Null(_target.VaultDeletesAt);
    }

    [UnitFact]
    public async Task GivenAnEndedPaidSubscriptionPaddleIsStillToCancel_WhenAPlanIsGranted_ThenPaddleIsAskedFirst()
    {
        // Arrange
        var current = await SubscriptionAsync(_target, SubscriptionSource.Paddle, SubscriptionStatus.Ended,
            s_now.AddDays(-1), cancelPending: true);
        _canceller.Setup(x => x.CancelAsync(_target.PublicId, It.IsAny<CancellationToken>()))
            .Callback(() => current.PaddleCancelPending = false).ReturnsAsync(true);

        // Act
        var output = await Granting().HandleAsync(Grant(), Token);

        // Assert
        Assert.True(output.Success);
        Assert.Equal(SubscriptionSource.Grant, current.Source);
        _canceller.Verify(x => x.CancelAsync(_target.PublicId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [UnitTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenPaddleCannotCancelAnEndedPaidSubscription_WhenAPlanIsGranted_ThenNothingIsGranted(bool throws)
    {
        // Arrange
        var current = await SubscriptionAsync(_target, SubscriptionSource.Paddle, SubscriptionStatus.Ended,
            s_now.AddDays(-1), cancelPending: true);
        var setup = _canceller.Setup(x => x.CancelAsync(_target.PublicId, It.IsAny<CancellationToken>()));

        if (throws)
        {
            setup.ThrowsAsync(new HttpRequestException("down"));
        }
        else
        {
            setup.ReturnsAsync(false);
        }

        // Act
        var output = await Granting().HandleAsync(Grant(), Token);

        // Assert
        IsRefused(output, GrantRefusal.PaddleUnavailable);
        Assert.Equal(SubscriptionSource.Paddle, current.Source);
        Assert.True(current.PaddleCancelPending);
        NothingWasAnnounced();
    }

    [UnitTheory]
    [InlineData(SubscriptionStatus.Active, 20)]
    [InlineData(SubscriptionStatus.PastDue, -5)]
    [InlineData(SubscriptionStatus.Cancelled, 5)]
    public async Task GivenAPaidSubscriptionThatAcceptsUploads_WhenAPlanIsGranted_ThenItIsRefusedUntilItIsCancelled(
        SubscriptionStatus status, int daysToEnd)
    {
        // Arrange
        var current = await SubscriptionAsync(_target, SubscriptionSource.Paddle, status, s_now.AddDays(daysToEnd));

        // Act
        var output = await Granting().HandleAsync(Grant(), Token);

        // Assert
        IsRefused(output, GrantRefusal.PaidSubscriptionLive);
        Assert.Contains("cancelled", output.Errors.Single());
        Assert.Equal(SubscriptionSource.Paddle, current.Source);
        Assert.Equal(0, _unitOfWork.Transactions);
        NothingWasAnnounced();
        NothingIdentifyingWasLogged();
    }

    [UnitFact]
    public async Task GivenNoAccountHasTheEmail_WhenAPlanIsGranted_ThenItSaysSoAndNothingMore()
    {
        // Act
        var output = await Granting().HandleAsync(Grant(x => x.Email = "nobody@example.com"), Token);

        // Assert
        IsRefused(output, GrantRefusal.AccountNotFound);
        Assert.Null(output.Data!.Subscription);
        Assert.Empty(_subscriptions.Query());
        NothingWasAnnounced();
    }

    [UnitFact]
    public async Task GivenTwoAccountsKeepTheEmail_WhenAPlanIsGranted_ThenItIsRefusedAsAmbiguous()
    {
        // Arrange
        AccountOf(Guid.NewGuid(), "GRACE.HOPPER@example.com");

        // Act
        var output = await Granting().HandleAsync(Grant(), Token);

        // Assert
        IsRefused(output, GrantRefusal.EmailAmbiguous);
        Assert.Empty(_subscriptions.Query());
    }

    [UnitFact]
    public async Task GivenACallerWhoIsNotTheOwner_WhenAPlanIsGranted_ThenItIsRefusedBeforeTheEmailIsLookedUp()
    {
        // Arrange
        _bed.TokenReads(HeimdallTokenReading.Trusted(new HeimdallIdentity(SignInTestBed.Person, HeimdallRole.User)));

        // Act
        var granted = await Granting().HandleAsync(Grant(x => x.Email = "nobody@example.com"), Token);
        var removed = await Removing().HandleAsync(Removal(x => x.Email = "nobody@example.com"), Token);

        // Assert
        IsRefused(granted, GrantRefusal.NotOwner);
        IsRefused(removed, GrantRefusal.NotOwner);
        Assert.Empty(_subscriptions.Query());
        NothingWasAnnounced();
    }

    [UnitFact]
    public async Task GivenTheOwnerWithTwoFactorAuthentication_WhenAPlanIsGranted_ThenTheChallengeComesBackAndNothingChanges()
    {
        // Arrange
        _bed.HeimdallSignsInAsAdmin(SignInTestBed.Challenged(SignInCommands.ChallengeToken, "App"));

        // Act
        var output = await Granting().HandleAsync(Grant(), Token);

        // Assert
        Assert.True(output.Success);
        Assert.Equal([AdminMessages.OwnerTwoFactorRequired], output.Messages);
        Assert.True(output.Data!.RequiresTwoFactor);
        Assert.Equal(SignInCommands.ChallengeToken, output.Data.ChallengeToken);
        Assert.Equal(["App"], output.Data.TwoFactorMethods);
        Assert.Empty(_subscriptions.Query());
        NothingWasAnnounced();
    }

    [UnitFact]
    public async Task GivenTheChallengesCode_WhenAPlanIsGranted_ThenItIsGranted()
    {
        // Act
        var output = await Granting().HandleAsync(Grant(x =>
        {
            x.Password = null;
            x.ChallengeToken = SignInCommands.ChallengeToken;
            x.Code = SignInCommands.Code;
        }), Token);

        // Assert
        Assert.True(output.Success);
        Assert.NotNull(SubscriptionOf(_target));
    }

    [UnitFact]
    public async Task GivenTheAccountSpentItsBudget_WhenAPlanIsGranted_ThenItWaitsAndHeimdallIsNotAsked()
    {
        // Arrange
        _bed.Limiter.Setup(x => x.TryAcquire(It.IsAny<string>(), It.IsAny<string>())).Returns(false);

        // Act
        var output = await Granting().HandleAsync(Grant(), Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([IdentityMessages.TooManyAttempts], output.Errors);
        HeimdallWasNotAsked();
    }

    [UnitFact]
    public async Task GivenHeimdallAsksToWait_WhenAPlanIsGranted_ThenItWaits()
    {
        // Arrange
        _bed.HeimdallSignsInAsAdmin(HeimdallResult<HeimdallAnswer<HeimdallSignIn>>.Answer(429,
            new HeimdallAnswer<HeimdallSignIn>(null, ["Too many requests."]), TimeSpan.FromSeconds(30)));

        // Act
        var output = await Granting().HandleAsync(Grant(), Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal([IdentityMessages.TooManyAttempts], output.Errors);
        Assert.Empty(_subscriptions.Query());
    }

    [UnitTheory]
    [InlineData("Platinum", null, "plan-invalid")]
    [InlineData("syncplus", null, "plan-invalid")]
    [InlineData(null, null, "plan-invalid")]
    [InlineData("Sync", -1, "grant-end-past")]
    [InlineData("Sync", 0, "grant-end-past")]
    public async Task GivenAPlanOrEndThatCannotBeGranted_WhenGranted_ThenItIsRefusedBeforeHeimdallIsAsked(string? plan,
        int? daysToEnd, string code)
    {
        // Act
        var output = await Granting().HandleAsync(Grant(x =>
        {
            x.Plan = plan;
            x.EndsAt = daysToEnd is { } days ? s_now.AddDays(days) : null;
        }), Token);

        // Assert
        Assert.False(output.Success);
        Assert.Equal(code, output.Data!.Refusal!.Code);
        HeimdallWasNotAsked();
    }

    [UnitTheory]
    [InlineData(null)]
    [InlineData(" ")]
    public async Task GivenNoEmail_WhenGranted_ThenItIsRefusedBeforeHeimdallIsAsked(string? email)
    {
        // Act
        var output = await Granting().HandleAsync(Grant(x => x.Email = email), Token);

        // Assert
        Assert.Equal([AdminMessages.EmailRequired], output.Errors);
        Assert.Equal("email-invalid", output.Data!.Refusal!.Code);
        HeimdallWasNotAsked();
    }

    [UnitFact]
    public async Task GivenNoReauthentication_WhenGranted_ThenItIsRefusedBeforeHeimdallIsAsked()
    {
        // Act
        var output = await Granting().HandleAsync(Grant(x => x.Password = null), Token);

        // Assert
        Assert.Equal([AdminMessages.OwnerReauthenticationRequired], output.Errors);
        HeimdallWasNotAsked();
    }

    [UnitFact]
    public async Task GivenPaymentsOff_WhenGrantedOrRemoved_ThenThereIsNothingToGrant()
    {
        // Act
        var output = await Granting(payments: false).HandleAsync(Grant(), Token);

        // Assert
        IsRefused(output, GrantRefusal.PaymentsDisabled);
        HeimdallWasNotAsked();
    }

    [UnitFact]
    public async Task GivenAnAgentDevice_WhenGranted_ThenItIsRefused()
    {
        // Act
        var granted = await Granting().HandleAsync(Grant(x => x.DeviceKind = DeviceKind.Agent), Token);
        var removed = await Removing().HandleAsync(Removal(x => x.DeviceKind = DeviceKind.Agent), Token);

        // Assert
        IsRefused(granted, GrantRefusal.AgentDevice);
        IsRefused(removed, GrantRefusal.AgentDevice);
        HeimdallWasNotAsked();
    }

    [UnitFact]
    public async Task GivenTheCallersAccountIsGone_WhenGranted_ThenItIsNotFound()
    {
        // Act
        var output = await Granting().HandleAsync(Grant(x => x.AccountId = Guid.NewGuid()), Token);

        // Assert
        Assert.Equal([AccountMessages.AccountNotFound], output.Errors);
        HeimdallWasNotAsked();
    }

    [UnitFact]
    public async Task GivenAnotherWriterSavesFirst_WhenAPlanIsGranted_ThenItIsReadAgainAndSaved()
    {
        // Arrange
        await SubscriptionAsync(_target, SubscriptionSource.Grant, SubscriptionStatus.Active, null);
        var flaky = new FlakyUpdates<Subscription>(_subscriptions, RelationalErrors.ConcurrencyMessage, 1);

        // Act
        var output = await Granting(subscriptions: flaky).HandleAsync(Grant(), Token);

        // Assert
        Assert.True(output.Success);
        Assert.Equal(2, flaky.Updates);
        _live.Verify(x => x.SubscriptionChangedAsync(_target.PublicId, It.IsAny<SubscriptionView>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [UnitTheory]
    [InlineData(RelationalErrors.ConcurrencyMessage, 3)]
    [InlineData("disk full", 1)]
    public async Task GivenTheGrantCannotBeSaved_WhenGranted_ThenItIsUnavailableAndNotAnnounced(string error,
        int updates)
    {
        // Arrange
        await SubscriptionAsync(_target, SubscriptionSource.Grant, SubscriptionStatus.Active, null);
        var flaky = new FlakyUpdates<Subscription>(_subscriptions, error, 10);

        // Act
        var output = await Granting(subscriptions: flaky).HandleAsync(Grant(), Token);

        // Assert
        IsRefused(output, GrantRefusal.Unavailable);
        Assert.Equal(updates, flaky.Updates);
        Assert.True(_unitOfWork.RolledBack);
        NothingWasAnnounced();
        Assert.DoesNotContain(_bed.Logs.Entries, entry => entry.ToString().Contains("The owner granted"));
    }

    [UnitFact]
    public async Task GivenAGrant_WhenItIsRemoved_ThenItEndsNowWithTheVaultDatedAndIsAnnounced()
    {
        // Arrange
        var current = await SubscriptionAsync(_target, SubscriptionSource.Grant, SubscriptionStatus.Active,
            s_now.AddDays(40));

        // Act
        var output = await Removing().HandleAsync(Removal(), Token);

        // Assert
        Assert.True(output.Success);
        Assert.Equal([AdminMessages.GrantRemoved], output.Messages);
        Assert.Equal(SubscriptionStatus.Ended, current.Status);
        Assert.Equal(s_now, current.CurrentPeriodEndsAt);
        var deletesAt = s_now + SubscriptionSettings.Default.VaultRetention;
        Assert.Equal(deletesAt, _target.VaultDeletesAt);
        Assert.Equal(deletesAt, output.Data!.VaultDeletesAt);
        Assert.Equal("Ended", output.Data.Subscription!.Status);
        Assert.False(output.Data.Subscription.Active);
        _live.Verify(x => x.SubscriptionChangedAsync(_target.PublicId,
            It.Is<SubscriptionView>(view => view.Status == "Ended" && !view.Active), It.IsAny<CancellationToken>()),
            Times.Once);
        Assert.Contains(_bed.Logs.Entries, entry => entry.ToString().Contains("removed an account's grant"));
        NothingIdentifyingWasLogged();
    }

    [UnitTheory]
    [InlineData(null, null, null)]
    [InlineData(SubscriptionSource.Paddle, SubscriptionStatus.Active, 20)]
    [InlineData(SubscriptionSource.Grant, SubscriptionStatus.Ended, -2)]
    [InlineData(SubscriptionSource.Grant, SubscriptionStatus.Active, -2)]
    public async Task GivenNoGrantThatAcceptsUploads_WhenTheGrantIsRemoved_ThenItIsRefusedAndNothingChanges(
        SubscriptionSource? source, SubscriptionStatus? status, int? daysToEnd)
    {
        // Arrange
        if (source is { } kind)
        {
            await SubscriptionAsync(_target, kind, status!.Value, s_now.AddDays(daysToEnd!.Value));
        }

        // Act
        var output = await Removing().HandleAsync(Removal(), Token);

        // Assert
        IsRefused(output, GrantRefusal.NoGrant);
        Assert.Null(_target.VaultDeletesAt);
        Assert.Equal(0, _unitOfWork.Transactions);
        NothingWasAnnounced();
    }
}
