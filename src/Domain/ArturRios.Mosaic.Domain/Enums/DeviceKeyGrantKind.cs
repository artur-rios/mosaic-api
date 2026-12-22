namespace ArturRios.Mosaic.Domain.Enums;

/// <summary>
///     What a key sealed to a device is (System Requirements Document §4.4): the vault key, which a full device receives,
///     or a project's content key, which an agent device receives for each of its projects.
/// </summary>
public enum DeviceKeyGrantKind
{
    VaultKey = 1,
    ContentKey = 2
}
