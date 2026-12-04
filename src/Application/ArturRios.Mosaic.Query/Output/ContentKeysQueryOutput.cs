using ArturRios.Mediator.Query;

namespace ArturRios.Mosaic.Query.Output;

/// <summary>
///     An account's content keys as a full device receives them (UC-10 step 3, FR-VK-15): each wrapped by the vault key,
///     which only the account's unlocked devices hold. The keys sealed to an agent device join this answer with pairing
///     (UC-11). Never logged (NFR-10).
/// </summary>
public class ContentKeysQueryOutput : QueryOutput
{
    /// <summary>Every current content key of the vault, sorted by identifier; none for an agent device.</summary>
    public List<ContentKeyOutput> ContentKeys { get; init; } = [];
}

/// <summary>
///     A content key: the identifier its items name (FR-VK-16), its kind, and the key wrapped by the vault key, in
///     base64.
/// </summary>
public class ContentKeyOutput
{
    public Guid Id { get; init; }

    /// <summary><c>Personal</c> for the vault's one personal key, <c>Project</c> for a project's.</summary>
    public string Kind { get; init; } = string.Empty;

    public string WrappedKey { get; init; } = string.Empty;
}
