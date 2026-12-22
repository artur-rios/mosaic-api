using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Infrastructure.Jobs;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace ArturRios.Mosaic.Infrastructure.Tests.Jobs;

public class EndedVaultDeletionJobTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 15, 3, 0, 0, TimeSpan.Zero);

    private readonly AsyncFakeRepository<Account, long> _accounts = new();
    private readonly Mock<IEndedVaultDeleter> _deleter = new();

    public EndedVaultDeletionJobTests()
    {
        _deleter.Setup(deleter => deleter.DeleteAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(VaultDeletionOutcome.Deleted);
        _deleter.Setup(deleter => deleter.EraseLeftContentsAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private EndedVaultDeletionJob Job()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IAsyncReadOnlyRepository<Account, long>>(_accounts);
        services.AddSingleton(_deleter.Object);

        return new EndedVaultDeletionJob(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            new FakeTimeProvider(s_now), NullLogger<EndedVaultDeletionJob>.Instance);
    }

    private async Task<Account> AccountAsync(DateTimeOffset? deletesAt, DateTimeOffset? deletedAt = null,
        SubscriptionStatus status = SubscriptionStatus.Ended)
    {
        var account = Account.Open(Guid.NewGuid(), s_now.AddDays(-90));
        account.VaultDeletesAt = deletesAt;
        account.VaultDeletedAt = deletedAt;
        account.Subscription = new Subscription { Account = account, Status = status };
        await _accounts.CreateAsync(account, Token);

        return account;
    }

    [UnitFact]
    public async Task GivenAccountsWithDeletionDates_WhenTheJobRuns_ThenOnlyThoseThatHavePassedAreDeleted()
    {
        // Arrange
        var passed = await AccountAsync(s_now.AddDays(-2));
        var today = await AccountAsync(s_now);
        var toCome = await AccountAsync(s_now.AddSeconds(1));
        var none = await AccountAsync(null);

        // Act
        await Job().RunAsync(Token);

        // Assert
        _deleter.Verify(deleter => deleter.DeleteAsync(passed.PublicId, It.IsAny<CancellationToken>()), Times.Once);
        _deleter.Verify(deleter => deleter.DeleteAsync(today.PublicId, It.IsAny<CancellationToken>()), Times.Once);
        _deleter.Verify(deleter => deleter.DeleteAsync(toCome.PublicId, It.IsAny<CancellationToken>()), Times.Never);
        _deleter.Verify(deleter => deleter.DeleteAsync(none.PublicId, It.IsAny<CancellationToken>()), Times.Never);
    }

    [UnitFact]
    public async Task GivenADeletionThatThrows_WhenTheJobRuns_ThenTheOthersAreStillDeleted()
    {
        // Arrange
        var first = await AccountAsync(s_now.AddDays(-2));
        var second = await AccountAsync(s_now.AddDays(-1));
        _deleter.Setup(deleter => deleter.DeleteAsync(first.PublicId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("database"));

        // Act
        await Job().RunAsync(Token);

        // Assert
        _deleter.Verify(deleter => deleter.DeleteAsync(second.PublicId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [UnitFact]
    public async Task GivenDeletedVaults_WhenTheJobRuns_ThenWhatWasLeftIsErasedAgainWhileTheirSubscriptionIsEnded()
    {
        // Arrange
        var ended = await AccountAsync(null, s_now.AddDays(-3));
        var resubscribed = await AccountAsync(null, s_now.AddDays(-3), SubscriptionStatus.Active);
        var never = await AccountAsync(null);
        _deleter.Setup(deleter => deleter.EraseLeftContentsAsync(ended.PublicId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("volume"));

        // Act
        await Job().RunAsync(Token);

        // Assert
        _deleter.Verify(deleter => deleter.EraseLeftContentsAsync(ended.PublicId, It.IsAny<CancellationToken>()),
            Times.Once);
        _deleter.Verify(deleter => deleter.EraseLeftContentsAsync(resubscribed.PublicId, It.IsAny<CancellationToken>()),
            Times.Never);
        _deleter.Verify(deleter => deleter.EraseLeftContentsAsync(never.PublicId, It.IsAny<CancellationToken>()),
            Times.Never);
    }
}
