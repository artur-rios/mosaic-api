using ArturRios.Mosaic.Infrastructure.Storage;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Infrastructure.Tests.Storage;

/// <summary>Functional: each test works on a directory of its own on the real file system.</summary>
public sealed class VolumeAccountContentEraserTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"mosaic-eraser-tests-{Guid.NewGuid():N}");
    private readonly VolumeContentStorage _storage;

    public VolumeAccountContentEraserTests()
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

    [FunctionalFact]
    public async Task GivenTwoAccountsContents_WhenOneAccountsAreErased_ThenOnlyItsGo()
    {
        // Arrange
        var closed = Guid.NewGuid();
        var other = Guid.NewGuid();
        await _storage.WriteAsync($"items/{closed:N}/a", new MemoryStream([1]), Token);
        await _storage.WriteAsync($"items/{closed:N}/b", new MemoryStream([2]), Token);
        await _storage.WriteAsync($"items/{other:N}/a", new MemoryStream([3]), Token);
        var eraser = new VolumeAccountContentEraser(_storage);

        // Act
        await eraser.EraseAsync(closed, Token);

        // Assert
        Assert.False(await _storage.ExistsAsync($"items/{closed:N}/a", Token));
        Assert.False(await _storage.ExistsAsync($"items/{closed:N}/b", Token));
        Assert.True(await _storage.ExistsAsync($"items/{other:N}/a", Token));
    }

    [FunctionalFact]
    public async Task GivenAnAccountThatStoredNothing_WhenItsContentsAreErased_ThenNothingFails()
    {
        // Arrange
        var eraser = new VolumeAccountContentEraser(_storage);

        // Act
        var erasing = eraser.EraseAsync(Guid.NewGuid(), Token);
        await erasing;

        // Assert
        Assert.True(erasing.IsCompletedSuccessfully);
    }

    [UnitFact]
    public void GivenAnAccount_WhenItsContentsPrefixIsAsked_ThenItIsTheOneUploadsStoreUnder()
    {
        // Arrange
        var account = Guid.Parse("0b6f8c55-4a3e-4f0e-9a51-6f3c2b1d7e90");

        // Act
        var prefix = VolumeAccountContentEraser.PrefixOf(account);

        // Assert
        Assert.Equal("items/0b6f8c554a3e4f0e9a516f3c2b1d7e90", prefix);
    }
}
