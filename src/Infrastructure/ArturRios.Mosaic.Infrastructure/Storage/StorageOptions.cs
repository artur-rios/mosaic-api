using ArturRios.Mosaic.Infrastructure.Configuration;

namespace ArturRios.Mosaic.Infrastructure.Storage;

/// <summary>Where the encrypted contents are kept: <c>MOSAIC_STORAGE_PATH</c>, the storage volume (IR-05).</summary>
public sealed class StorageOptions
{
    public const string PathVariable = "MOSAIC_STORAGE_PATH";

    /// <summary>The volume's directory, as a full path.</summary>
    public string RootPath { get; init; } = string.Empty;

    public static StorageOptions Read(SettingsReader settings)
    {
        var path = settings.Required(PathVariable);

        return new StorageOptions { RootPath = path.Length == 0 ? string.Empty : Path.GetFullPath(path) };
    }
}
