namespace ArturRios.Mosaic.Shared.Sync;

/// <summary>
///     How long the Trash keeps an item on this server (Operations &amp; Infrastructure Document §3), from
///     <c>MOSAIC_TRASH_RETENTION_DAYS</c>: the daily purge deletes every item put there longer ago (UC-53, FR-TR-06).
/// </summary>
/// <param name="Retention">How long an item stays in the Trash before the purge deletes it.</param>
public sealed record TrashSettings(TimeSpan Retention)
{
    public const string RetentionDaysVariable = "MOSAIC_TRASH_RETENTION_DAYS";

    /// <summary>Thirty days (FR-TR-06), which the apps count down in the Trash too (FR-TR-02).</summary>
    public const int DefaultRetentionDays = 30;

    public const int MinimumRetentionDays = 1;

    public const int MaximumRetentionDays = 3650;

    public static TrashSettings Default { get; } = new(TimeSpan.FromDays(DefaultRetentionDays));
}
