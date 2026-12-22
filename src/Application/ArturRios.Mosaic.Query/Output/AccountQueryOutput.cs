using ArturRios.Mediator.Query;

namespace ArturRios.Mosaic.Query.Output;

/// <summary>
///     An account's details (UC-07 step 2, FR-AC-14). <see cref="Name" /> and <see cref="Email" /> are personal data,
///     returned only to the account's own full devices and never logged.
/// </summary>
public class AccountQueryOutput : QueryOutput
{
    /// <summary>The identity's name as Heimdall held it at the last sign-in; none before the first sign-in since UC-07.</summary>
    public string? Name { get; init; }

    /// <summary>The identity's email as Heimdall held it at the last sign-in; none before the first sign-in since UC-07.</summary>
    public string? Email { get; init; }

    /// <summary>When the account was created.</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>The plan, on a server that takes payments; <see langword="null" /> on one without, which has no plans (FR-BL-14).</summary>
    public AccountPlanOutput? Plan { get; init; }

    /// <summary>What the account stores against its quota.</summary>
    public AccountStorageOutput Storage { get; init; } = new();
}

/// <summary>
///     The account's plan on a server that takes payments: its subscription's while it accepts uploads; none otherwise.
/// </summary>
public class AccountPlanOutput
{
    /// <summary><c>Sync</c>, <c>SyncPlus</c> or <c>SyncPro</c>; <see langword="null" /> without a plan.</summary>
    public string? Plan { get; init; }

    /// <summary>When the plan renews or ends; <see langword="null" /> without a plan or for a grant with no end.</summary>
    public DateTimeOffset? RenewsAt { get; init; }

    /// <summary>
    ///     Whether the plan is the server's owner's grant (UC-77): it ends at <see cref="RenewsAt" />, or never, and does
    ///     not renew.
    /// </summary>
    public bool Granted { get; init; }
}

/// <summary>
///     The account's stored bytes against its quota, and its item limit: the limits its uploads are held to, so a device
///     refuses a file too large before copying it into the vault (UC-23 AF-01).
/// </summary>
public class AccountStorageOutput
{
    /// <summary>The total size of the account's current revisions.</summary>
    public long StoredBytes { get; init; }

    /// <summary>The most the account may store; <see langword="null" /> for no limit, or no plan yet.</summary>
    public long? QuotaBytes { get; init; }

    /// <summary>
    ///     The largest item, encrypted, the account may upload; <see langword="null" /> for no limit, or no plan (an account
    ///     on the hosted server without a subscription uploads nothing).
    /// </summary>
    public long? ItemBytes { get; init; }
}
