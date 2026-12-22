using ArturRios.Mosaic.Data.Configuration;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Vault;
using ArturRios.Mosaic.WebApi.Tests.Support;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Functional;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace ArturRios.Mosaic.WebApi.Tests.Data;

/// <summary>
///     A content key's kind in PostgreSQL (UC-10): an account has at most one personal key that is not retired, which a
///     unique filtered index holds even when several writers race, and the migration that added the kind marks the keys
///     stored before it without guessing.
/// </summary>
public class ContentKeyKindTests(FunctionalFixture fixture) : FunctionalTest(fixture)
{
    /// <summary>The migration before the kind: the schema the backfill starts from.</summary>
    private const string BeforeTheKind = "20261204181859_AddVaultKeys";

    private static readonly DateTimeOffset s_now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

    private static byte[] Wrapped() => [.. Enumerable.Repeat((byte)7, 73)];

    private static ContentKey Key(long accountId, ContentKeyKind kind, DateTimeOffset? retiredAt = null)
    {
        var key = ContentKey.Of(accountId, new WrappedContentKey(Guid.NewGuid(), Wrapped(), kind));
        key.RetiredAt = retiredAt;

        return key;
    }

    private static async Task<long> AccountIdAsync(WebApiHost<Program> server, Guid accountId) =>
        await QueryDatabaseAsync(server, database => database.Accounts.Where(x => x.PublicId == accountId)
            .Select(x => x.Id).SingleAsync(Token));

    /// <summary>Saves <paramref name="key" /> from a context of its own: false when the database refuses it as a duplicate.</summary>
    private static async Task<bool> SaveAsync(WebApiHost<Program> server, ContentKey key)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        database.ContentKeys.Add(key);

        try
        {
            await database.SaveChangesAsync(Token);

            return true;
        }
        catch (DbUpdateException error) when (IsDuplicate(error))
        {
            return false;
        }
    }

    private static bool IsDuplicate(DbUpdateException error) =>
        error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    [FunctionalFact]
    public async Task GivenWritersRacingToStoreAPersonalKeyForOneAccount_WhenEachSaves_ThenExactlyOneIsStored()
    {
        // Arrange
        var server = StartServer();
        var accountId = await AccountIdAsync(server, (await SignInDeviceAsync(server)).AccountId);
        var keys = Enumerable.Range(0, 4).Select(_ => Key(accountId, ContentKeyKind.Personal)).ToList();

        // Act
        var saved = await Task.WhenAll(keys.Select(key => Task.Run(() => SaveAsync(server, key), Token)));

        // Assert
        Assert.Single(saved, stored => stored);
        Assert.Equal(1, await QueryDatabaseAsync(server, database => database.ContentKeys
            .CountAsync(x => x.AccountId == accountId && x.Kind == ContentKeyKind.Personal, Token)));
    }

    [FunctionalFact]
    public async Task GivenARetiredPersonalKeyAndProjectsKeys_WhenANewPersonalKeyIsStored_ThenTheIndexAllowsIt()
    {
        // Arrange
        var server = StartServer();
        var accountId = await AccountIdAsync(server, (await SignInDeviceAsync(server)).AccountId);
        var otherAccountId = await AccountIdAsync(server, (await SignInDeviceAsync(server)).AccountId);
        Assert.True(await SaveAsync(server, Key(accountId, ContentKeyKind.Personal, s_now)));
        Assert.True(await SaveAsync(server, Key(accountId, ContentKeyKind.Project)));
        Assert.True(await SaveAsync(server, Key(accountId, ContentKeyKind.Project)));
        Assert.True(await SaveAsync(server, Key(otherAccountId, ContentKeyKind.Personal)));

        // Act
        var stored = await SaveAsync(server, Key(accountId, ContentKeyKind.Personal));

        // Assert
        Assert.True(stored);
        Assert.Equal(1, await QueryDatabaseAsync(server, database => database.ContentKeys.CountAsync(
            x => x.AccountId == accountId && x.Kind == ContentKeyKind.Personal && x.RetiredAt == null, Token)));
    }

    [FunctionalFact]
    public async Task GivenKeysStoredBeforeTheKind_WhenTheMigrationRuns_ThenAnAccountsOnlyKeyIsPersonalAndNoneIsGuessed()
    {
        // Arrange
        var connection = new NpgsqlConnectionStringBuilder(Fixture.ConnectionString)
        {
            Database = $"mosaic_kind_{Guid.NewGuid():N}"
        }.ConnectionString;
        await using var database = DesignTimeDbContextFactory.Create(connection);
        var migrator = database.GetService<IMigrator>();

        try
        {
            await migrator.MigrateAsync(BeforeTheKind, Token);
            var single = await InsertAccountAsync(database);
            var several = await InsertAccountAsync(database);
            var retiredBeside = await InsertAccountAsync(database);
            var singleKey = await InsertKeyAsync(database, single, null);
            var severalKeys = new[] { await InsertKeyAsync(database, several, null), await InsertKeyAsync(database, several, null) };
            var retiredKey = await InsertKeyAsync(database, retiredBeside, s_now);
            var currentKey = await InsertKeyAsync(database, retiredBeside, null);

            // Act
            await migrator.MigrateAsync(cancellationToken: Token);

            // Assert
            var kinds = await database.ContentKeys.AsNoTracking().ToDictionaryAsync(x => x.PublicId, x => x.Kind, Token);
            Assert.Equal(ContentKeyKind.Personal, kinds[singleKey]);
            Assert.All(severalKeys, key => Assert.Equal(ContentKeyKind.Project, kinds[key]));
            Assert.Equal(ContentKeyKind.Project, kinds[retiredKey]);
            Assert.Equal(ContentKeyKind.Personal, kinds[currentKey]);
        }
        finally
        {
            await database.Database.EnsureDeletedAsync(CancellationToken.None);
        }
    }

    /// <summary>
    ///     An account as the schema before the kind stored it, through SQL: the model has columns added since. Answers its
    ///     identifier.
    /// </summary>
    private static async Task<long> InsertAccountAsync(AppDbContext database)
    {
        var id = Guid.NewGuid();
        var identity = Guid.NewGuid();
        await database.Database.ExecuteSqlAsync(
            $"INSERT INTO account (public_id, heimdall_identity_id, next_revision, stored_bytes, created_at) VALUES ({id}, {identity}, 1, 0, {s_now})",
            Token);

        return await database.Database
            .SqlQuery<long>($"SELECT id AS \"Value\" FROM account WHERE public_id = {id}")
            .SingleAsync(Token);
    }

    /// <summary>A content key as the schema before the kind stored it, through SQL: the model has the kind now.</summary>
    private static async Task<Guid> InsertKeyAsync(AppDbContext database, long accountId, DateTimeOffset? retiredAt)
    {
        var id = Guid.NewGuid();
        var wrapped = Wrapped();
        await database.Database.ExecuteSqlAsync(
            $"INSERT INTO content_key (account_id, public_id, wrapped_key, retired_at) VALUES ({accountId}, {id}, {wrapped}, {retiredAt})",
            Token);

        return id;
    }
}
