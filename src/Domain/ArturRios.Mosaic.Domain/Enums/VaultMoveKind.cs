namespace ArturRios.Mosaic.Domain.Enums;

/// <summary>
///     Where a vault was moved (UC-55, FR-RM-05, BR-41): another Mosaic server, a device that keeps it alone and no longer
///     syncs (AF-05), a folder on a computer, Dropbox or OneDrive (UC-56 to UC-58).
/// </summary>
public enum VaultMoveKind
{
    Server = 1,
    Device = 2,
    Folder = 3,
    Dropbox = 4,
    OneDrive = 5
}
