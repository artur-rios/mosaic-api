namespace ArturRios.Mosaic.Shared.Billing;

/// <summary>
///     How long the server keeps an account's encrypted vault once its subscription ended, from
///     <c>MOSAIC_SUBSCRIPTION_VAULT_RETENTION_DAYS</c> (FR-BL-09, BR-65), and how long before a scheduled downgrade the
///     devices are warned that the data does not fit it, from <c>MOSAIC_SUBSCRIPTION_DOWNGRADE_WARNING_DAYS</c> (FR-BL-07,
///     UC-73 AF-03): Operations &amp; Infrastructure Document §3.
/// </summary>
/// <param name="VaultRetention">How long the vault is kept before the daily job deletes it.</param>
/// <param name="DowngradeWarning">How long before the renewal the devices are warned.</param>
public sealed record SubscriptionSettings(TimeSpan VaultRetention, TimeSpan DowngradeWarning)
{
    public const string VaultRetentionDaysVariable = "MOSAIC_SUBSCRIPTION_VAULT_RETENTION_DAYS";

    /// <summary>Thirty days (FR-BL-09), which the apps show as the vault's deletion date (FR-BL-10).</summary>
    public const int DefaultVaultRetentionDays = 30;

    public const int MinimumVaultRetentionDays = 1;

    public const int MaximumVaultRetentionDays = 3650;

    public const string DowngradeWarningDaysVariable = "MOSAIC_SUBSCRIPTION_DOWNGRADE_WARNING_DAYS";

    /// <summary>A week before the renewal (Operations &amp; Infrastructure Document §3).</summary>
    public const int DefaultDowngradeWarningDays = 7;

    public const int MinimumDowngradeWarningDays = 1;

    public const int MaximumDowngradeWarningDays = 60;

    public static SubscriptionSettings Default { get; } = new(TimeSpan.FromDays(DefaultVaultRetentionDays),
        TimeSpan.FromDays(DefaultDowngradeWarningDays));
}
