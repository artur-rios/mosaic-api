namespace ArturRios.Mosaic.Domain.Enums;

/// <summary>Where a subscription is in its lifecycle (Use Case Specification Document §4.7).</summary>
public enum SubscriptionStatus
{
    /// <summary>Paid, or granted: the account syncs within its plan.</summary>
    Active = 1,

    /// <summary>A renewal payment failed and Paddle is retrying it: the account still syncs (UC-75 AF-05).</summary>
    PastDue = 2,

    /// <summary>Cancelled: the plan holds until the end of the period paid, then the subscription ends (UC-74 AF-01).</summary>
    Cancelled = 3,

    /// <summary>Over: the server accepts no uploads and deletes the vault after its retention (UC-76).</summary>
    Ended = 4
}
