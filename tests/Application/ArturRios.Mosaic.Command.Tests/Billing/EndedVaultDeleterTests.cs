using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mosaic.Command.Billing;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Storage;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace ArturRios.Mosaic.Command.Tests.Billing;

public class EndedVaultDeleterTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 15, 3, 0, 0, TimeSpan.Zero);

    private readonly AsyncFakeRepository<Account, long> _accounts = new();
    private readonly AsyncFakeRepository<Subscription, long> _subscriptions = new();
    private readonly AsyncFakeRepository<Item, long> _items = new();
    private readonly AsyncFakeRepository<ContentKey, long> _keys = new();
    private readonly AsyncFakeRepository<VaultEnvelope, long> _envelopes = new();
    private readonly AsyncFakeRepository<DeviceKeyGrant, long> _grants = new();
    private readonly AsyncFakeRepository<Pairing, long> _pairings = new();
    private readonly AsyncFakeRepository<KeyReplacementClaim, long> _claims = new();
    private readonly RecordingUnitOfWork _unitOfWork = new();
    private readonly Mock<IAccountContentEraser> _eraser = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private EndedVaultDeleter Deleter(IAsyncRepository<Subscription, long>? subscriptions = null) =>
        new(_accounts, subscriptions ?? _subscriptions, _items, _keys, _envelopes, _grants, _pairings, _claims, _unitOfWork,
            _eraser.Object, new FakeTimeProvider(s_now), NullLogger<EndedVaultDeleter>.Instance);

    /// <summary>
    ///     An account with a vault, its subscription <paramref name="status" />, its deletion due at <paramref name="due" />.
    /// </summary>
    private async Task<(Account Account, Subscription Subscription, Device Device)> VaultAsync(DateTimeOffset? due,
        SubscriptionStatus status = SubscriptionStatus.Ended)
    {
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-90));
        account.StoredBytes = 300;
        account.NextRevision = 7;
        account.VaultDeletesAt = due;
        await _accounts.CreateAsync(account, Token);
        var device = new Device { Account = account, AccountId = account.Id, PublicId = Guid.NewGuid(), Name = "Laptop" };
        account.Devices.Add(device);
        var subscription = new Subscription
        {
            Account = account,
            AccountId = account.Id,
            Source = SubscriptionSource.Paid,
            Plan = Plan.Sync,
            Period = BillingPeriod.Monthly,
            Status = status,
            ProviderSubscriptionId = "c4a1d2e3-0000-4000-8000-0000000000b1",
            CurrentPeriodEndsAt = status == SubscriptionStatus.Active ? s_now.AddDays(30) : s_now.AddDays(-30)
        };
        await _subscriptions.CreateAsync(subscription, Token);
        var key = new ContentKey
        {
            AccountId = account.Id,
            Account = account,
            PublicId = Guid.NewGuid(),
            Kind = ContentKeyKind.Personal
        };
        await _keys.CreateAsync(key, Token);
        await _items.CreateAsync(new Item
        {
            AccountId = account.Id,
            Account = account,
            PublicId = Guid.NewGuid(),
            ContentKey = key,
            ContentKeyId = key.Id,
            Size = 300
        }, Token);

        foreach (var kind in new[] { VaultEnvelopeKind.Passphrase, VaultEnvelopeKind.Recovery })
        {
            await _envelopes.CreateAsync(new VaultEnvelope { AccountId = account.Id, Account = account, Kind = kind }, Token);
        }

        await _grants.CreateAsync(
            new DeviceKeyGrant { Device = device, DeviceId = device.Id, Kind = DeviceKeyGrantKind.VaultKey }, Token);
        await _pairings.CreateAsync(new Pairing { AccountId = account.Id, Account = account, PublicId = Guid.NewGuid() },
            Token);
        await _claims.CreateAsync(new KeyReplacementClaim { AccountId = account.Id, Account = account }, Token);

        return (account, subscription, device);
    }

    private async Task<(int Items, int Keys, int Envelopes, int Grants, int Pairings, int Claims)> HeldAsync(Account account)
    {
        var id = account.Id;

        return (
            (await _items.GetAllAsync(Token)).Data!.Count(x => x.AccountId == id),
            (await _keys.GetAllAsync(Token)).Data!.Count(x => x.AccountId == id),
            (await _envelopes.GetAllAsync(Token)).Data!.Count(x => x.AccountId == id),
            (await _grants.GetAllAsync(Token)).Data!.Count(x => x.Device.AccountId == id),
            (await _pairings.GetAllAsync(Token)).Data!.Count(x => x.AccountId == id),
            (await _claims.GetAllAsync(Token)).Data!.Count(x => x.AccountId == id));
    }

    [UnitFact]
    public async Task GivenAVaultPastItsDeletionDate_WhenItIsDeleted_ThenItsRecordsAndContentsGoAndTheAccountStays()
    {
        // Arrange
        var (account, _, device) = await VaultAsync(s_now.AddSeconds(-1));
        var other = await VaultAsync(s_now.AddDays(3));

        // Act
        var outcome = await Deleter().DeleteAsync(account.PublicId, Token);

        // Assert
        Assert.Equal(VaultDeletionOutcome.Deleted, outcome);
        Assert.Equal((0, 0, 0, 0, 0, 0), await HeldAsync(account));
        Assert.Equal((1, 1, 2, 1, 1, 1), await HeldAsync(other.Account));
        Assert.Equal(0, account.StoredBytes);
        Assert.Null(account.VaultDeletesAt);
        Assert.Equal(s_now, account.VaultDeletedAt);
        Assert.Equal(7, account.NextRevision);
        Assert.Contains(device, account.Devices);
        Assert.False(_unitOfWork.RolledBack);
        _eraser.Verify(eraser => eraser.EraseAsync(account.PublicId, It.IsAny<CancellationToken>()), Times.Once);
        _eraser.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenAVaultWhoseDateIsToCome_WhenItIsDeleted_ThenNothingIsDue()
    {
        // Arrange
        var (account, _, _) = await VaultAsync(s_now.AddMinutes(1));

        // Act
        var outcome = await Deleter().DeleteAsync(account.PublicId, Token);

        // Assert
        Assert.Equal(VaultDeletionOutcome.NotDue, outcome);
        Assert.Equal((1, 1, 2, 1, 1, 1), await HeldAsync(account));
        Assert.Equal(0, _unitOfWork.Transactions);
    }

    [UnitFact]
    public async Task GivenAnAccountThatSubscribedAgain_WhenItsVaultIsDeleted_ThenItStays()
    {
        // Arrange
        var (account, _, _) = await VaultAsync(s_now.AddDays(-1), SubscriptionStatus.Active);

        // Act
        var outcome = await Deleter().DeleteAsync(account.PublicId, Token);

        // Assert
        Assert.Equal(VaultDeletionOutcome.NotDue, outcome);
        Assert.Equal((1, 1, 2, 1, 1, 1), await HeldAsync(account));
        Assert.Null(account.VaultDeletedAt);
        _eraser.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenASubscriptionSavedMeanwhile_WhenTheVaultIsDeleted_ThenTheDeletionRollsBackAndNothingIsErased()
    {
        // Arrange
        var (account, _, _) = await VaultAsync(s_now.AddDays(-1));
        var resubscribed = new FailingUpdates<Subscription>(_subscriptions, RelationalErrors.ConcurrencyMessage);

        // Act
        var outcome = await Deleter(resubscribed).DeleteAsync(account.PublicId, Token);

        // Assert
        Assert.Equal(VaultDeletionOutcome.Unavailable, outcome);
        Assert.True(_unitOfWork.RolledBack);
        Assert.Equal((1, 1, 2, 1, 1, 1), await HeldAsync(account));
        _eraser.VerifyNoOtherCalls();
    }

    [UnitFact]
    public async Task GivenAStorageVolumeThatFails_WhenTheVaultIsDeleted_ThenTheRecordsGoAndTheContentsAreLeftForLater()
    {
        // Arrange
        var (account, _, _) = await VaultAsync(s_now.AddDays(-1));
        _eraser.Setup(eraser => eraser.EraseAsync(account.PublicId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("volume"));

        // Act
        var outcome = await Deleter().DeleteAsync(account.PublicId, Token);

        // Assert
        Assert.Equal(VaultDeletionOutcome.ContentsLeft, outcome);
        Assert.Equal((0, 0, 0, 0, 0, 0), await HeldAsync(account));
        Assert.Equal(s_now, account.VaultDeletedAt);
    }

    [UnitTheory]
    [InlineData(SubscriptionStatus.Ended, true)]
    [InlineData(SubscriptionStatus.Active, false)]
    public async Task GivenADeletedVault_WhenWhatWasLeftIsErasedAgain_ThenItIsOnlyWhileTheSubscriptionIsEnded(
        SubscriptionStatus status, bool erased)
    {
        // Arrange
        var (account, _, _) = await VaultAsync(null, status);
        account.VaultDeletedAt = s_now.AddDays(-1);

        // Act
        var nothingLeft = await Deleter().EraseLeftContentsAsync(account.PublicId, Token);

        // Assert
        Assert.True(nothingLeft);
        _eraser.Verify(eraser => eraser.EraseAsync(account.PublicId, It.IsAny<CancellationToken>()),
            erased ? Times.Once() : Times.Never());
    }

    [UnitFact]
    public async Task GivenAnEraseThatFailsAgain_WhenWhatWasLeftIsErased_ThenItIsLeftForTheNextRun()
    {
        // Arrange
        var (account, _, _) = await VaultAsync(null);
        account.VaultDeletedAt = s_now.AddDays(-1);
        _eraser.Setup(eraser => eraser.EraseAsync(account.PublicId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("volume"));

        // Act
        var nothingLeft = await Deleter().EraseLeftContentsAsync(account.PublicId, Token);

        // Assert
        Assert.False(nothingLeft);
    }

    [UnitFact]
    public async Task GivenAVaultNeverDeleted_WhenWhatWasLeftIsErased_ThenNothingIsErased()
    {
        // Arrange
        var (account, _, _) = await VaultAsync(null);

        // Act
        var nothingLeft = await Deleter().EraseLeftContentsAsync(account.PublicId, Token);

        // Assert
        Assert.True(nothingLeft);
        _eraser.VerifyNoOtherCalls();
    }
}
