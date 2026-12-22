namespace ArturRios.Mosaic.Domain.Enums;

/// <summary>
///     What a content key encrypts (System Requirements Document §4.4): the account's personal items, or one project's
///     items. A vault has exactly one personal key that is not retired, so a device that joins it knows which key is its
///     personal one without guessing (UC-10), and a project's agents never receive it (§7).
/// </summary>
public enum ContentKeyKind
{
    Personal = 1,
    Project = 2
}
