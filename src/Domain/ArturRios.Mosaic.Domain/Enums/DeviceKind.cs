namespace ArturRios.Mosaic.Domain.Enums;

/// <summary>
///     What a device may do (System Requirements Document §4.5): a full device holds the vault key, an agent
///     device only the content keys of the projects it was given.
/// </summary>
public enum DeviceKind
{
    Full = 1,
    Agent = 2
}
