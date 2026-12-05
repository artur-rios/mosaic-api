using System.Text;
using ArturRios.Mosaic.Infrastructure.Storage;
using ArturRios.Mosaic.Infrastructure.Tests.Support;
using ArturRios.Mosaic.Shared.Health;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Infrastructure.Tests.Storage;

/// <summary>Functional: each test works on a directory of its own on the real file system.</summary>
public sealed class VolumeContentStorageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"mosaic-storage-tests-{Guid.NewGuid():N}");
    private readonly VolumeContentStorage _storage;

    public VolumeContentStorageTests()
    {
        _storage = new VolumeContentStorage(new StorageOptions { RootPath = _root });
        _storage.EnsureRootExists();
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static MemoryStream Content(string text) => new(Encoding.UTF8.GetBytes(text));

    private async Task<string?> ReadAsync(string key)
    {
        await using var stream = await _storage.OpenReadAsync(key, Token);

        if (stream is null)
        {
            return null;
        }

        using var reader = new StreamReader(stream);

        return await reader.ReadToEndAsync(Token);
    }

    [FunctionalFact]
    public async Task GivenAContent_WhenWrittenAndReadBack_ThenItIsTheSameBytes()
    {
        // Arrange
        const string key = "vault-1/item-2/revision-3";

        // Act
        await _storage.WriteAsync(key, Content("encrypted bytes"), Token);

        // Assert
        Assert.Equal("encrypted bytes", await ReadAsync(key));
        Assert.True(await _storage.ExistsAsync(key, Token));
        Assert.True(File.Exists(Path.Combine(_root, "vault-1", "item-2", "revision-3")));
    }

    [FunctionalFact]
    public async Task GivenAStoredContent_WhenWrittenAgain_ThenTheNewContentReplacesItAndNoTemporaryFileIsLeft()
    {
        // Arrange
        await _storage.WriteAsync("item", Content("first"), Token);

        // Act
        await _storage.WriteAsync("item", Content("second, longer"), Token);

        // Assert
        Assert.Equal("second, longer", await ReadAsync("item"));
        Assert.Equal([Path.Combine(_root, "item")], Directory.GetFiles(_root));
    }

    [FunctionalFact]
    public async Task GivenAWriteThatFailsHalfway_WhenItFails_ThenThePreviousContentStaysWholeAndNoTemporaryFileIsLeft()
    {
        // Arrange
        await _storage.WriteAsync("item", Content("previous"), Token);

        // Act
        var writing = () => _storage.WriteAsync("item", new FailingStream(), Token);

        // Assert
        await Assert.ThrowsAsync<IOException>(writing);
        Assert.Equal("previous", await ReadAsync("item"));
        Assert.Equal([Path.Combine(_root, "item")], Directory.GetFiles(_root));
    }

    [FunctionalFact]
    public async Task GivenNoContent_WhenRead_ThenThereIsNone()
    {
        // Arrange
        const string key = "missing/item";

        // Act
        var stream = await _storage.OpenReadAsync(key, Token);

        // Assert
        Assert.Null(stream);
        Assert.False(await _storage.ExistsAsync(key, Token));
    }

    [FunctionalFact]
    public async Task GivenAStoredContent_WhenDeleted_ThenItIsGoneAndASecondDeleteFindsNothing()
    {
        // Arrange
        await _storage.WriteAsync("item", Content("bytes"), Token);

        // Act
        var first = await _storage.DeleteAsync("item", Token);
        var second = await _storage.DeleteAsync("item", Token);

        // Assert
        Assert.True(first);
        Assert.False(second);
        Assert.False(await _storage.ExistsAsync("item", Token));
    }

    [FunctionalTheory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("../outside")]
    [InlineData("vault/../../outside")]
    [InlineData("/etc/passwd")]
    [InlineData("vault\\item")]
    [InlineData("vault//item")]
    [InlineData("vault/")]
    [InlineData(".hidden")]
    [InlineData("vault/.tmp-file")]
    [InlineData("C:/outside")]
    [InlineData("vault/item name")]
    public async Task GivenAKeyThatCouldLeaveTheStorage_WhenUsed_ThenEveryOperationRefusesIt(string key)
    {
        // Arrange
        var operations = new Func<Task>[]
        {
            () => _storage.WriteAsync(key, Content("bytes"), Token),
            () => _storage.OpenReadAsync(key, Token),
            () => _storage.DeleteAsync(key, Token),
            () => _storage.ExistsAsync(key, Token)
        };

        // Act
        foreach (var operation in operations)
        {
            // Assert
            await Assert.ThrowsAsync<ArgumentException>(operation);
        }
    }

    [FunctionalFact]
    public void GivenAKeyLongerThanAllowed_WhenItsPathIsAsked_ThenItIsRefused()
    {
        // Arrange
        var key = new string('a', 256);

        // Act
        var resolving = () => _storage.PathOf(key);

        // Assert
        Assert.Throws<ArgumentException>(resolving);
    }

    [FunctionalFact]
    public async Task GivenAWritableVolume_WhenItsHealthIsChecked_ThenItIsHealthyAndLeavesNoProbe()
    {
        // Arrange
        var check = new StorageHealthCheck(_storage);

        // Act
        var status = await check.CheckAsync(Token);

        // Assert
        Assert.Equal(HealthStatuses.Healthy, status);
        Assert.Equal("storage", check.Name);
        Assert.True(check.IsRequired);
        Assert.Empty(Directory.GetFileSystemEntries(_root));
    }

    [FunctionalFact]
    public async Task GivenAVolumeThatWentAway_WhenItsHealthIsChecked_ThenItIsUnhealthyAndNotRecreated()
    {
        // Arrange
        Directory.Delete(_root, recursive: true);
        var check = new StorageHealthCheck(_storage);

        // Act
        var status = await check.CheckAsync(Token);

        // Assert
        Assert.Equal(HealthStatuses.Unhealthy, status);
        Assert.False(Directory.Exists(_root));
    }

    [UnitFact]
    public void GivenARelativePath_WhenTheOptionsAreRead_ThenTheRootIsMadeAbsolute()
    {
        // Arrange
        var reader = TestSettings.Reader(new Dictionary<string, string?> { ["MOSAIC_STORAGE_PATH"] = "storage" });

        // Act
        var options = StorageOptions.Read(reader);

        // Assert
        Assert.Equal(Path.GetFullPath("storage"), options.RootPath);
    }

    private sealed class FailingStream : Stream
    {
        private bool _gaveSome;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_gaveSome)
            {
                throw new IOException("The upload was cut off.");
            }

            _gaveSome = true;
            buffer[offset] = (byte)'x';

            return 1;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [FunctionalFact]
    public async Task GivenContentsUnderAKey_WhenAllUnderItAreDeleted_ThenOnlyThoseGoAndAreCounted()
    {
        // Arrange
        await _storage.WriteAsync("items/account-a/one", Content("1"), Token);
        await _storage.WriteAsync("items/account-a/two", Content("2"), Token);
        await _storage.WriteAsync("items/account-b/one", Content("3"), Token);
        await _storage.WriteAsync("items/account-ab", Content("4"), Token);

        // Act
        var removed = await _storage.DeleteAllAsync("items/account-a", Token);

        // Assert
        Assert.Equal(2, removed);
        Assert.False(await _storage.ExistsAsync("items/account-a/one", Token));
        Assert.False(Directory.Exists(Path.Combine(_root, "items", "account-a")));
        Assert.Equal("3", await ReadAsync("items/account-b/one"));
        Assert.Equal("4", await ReadAsync("items/account-ab"));
    }

    [FunctionalFact]
    public async Task GivenNothingUnderAKey_WhenAllUnderItAreDeleted_ThenNoneIsCounted()
    {
        // Act
        var removed = await _storage.DeleteAllAsync("items/nobody", Token);

        // Assert
        Assert.Equal(0, removed);
    }

    [FunctionalFact]
    public async Task GivenAKeyLeavingTheVolume_WhenAllUnderItAreDeleted_ThenItIsRefused()
    {
        // Act
        var deleting = () => _storage.DeleteAllAsync("../outside", Token);

        // Assert
        await Assert.ThrowsAsync<ArgumentException>(deleting);
    }
}
