namespace ArturRios.Mosaic.Shared.Billing;

/// <summary>
///     How long the server keeps an account's encrypted vault once its subscription ended (Operations &amp; Infrastructure
///     Document §3), from <c>MOSAIC_SUBSCRIPTION_VAULT_RETENTION_DAYS</c> (FR-BL-09, BR-65).
/// </summary>
/// <param name="VaultRetention">How long the vault is kept before the daily job deletes it.</param>
public sealed record SubscriptionSettings(TimeSpan VaultRetention)
{
    public const string VaultRetentionDaysVariable = "MOSAIC_SUBSCRIPTION_VAULT_RETENTION_DAYS";

    /// <summary>Thirty days (FR-BL-09), which the apps show as the vault's deletion date (FR-BL-10).</summary>
    public const int DefaultVaultRetentionDays = 30;

    public const int MinimumVaultRetentionDays = 1;

    public const int MaximumVaultRetentionDays = 3650;

    public static SubscriptionSettings Default { get; } = new(TimeSpan.FromDays(DefaultVaultRetentionDays));
}
