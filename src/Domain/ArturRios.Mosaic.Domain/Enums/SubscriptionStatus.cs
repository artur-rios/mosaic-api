namespace ArturRios.Mosaic.Domain.Enums;

/// <summary>Where a subscription is in its lifecycle (Use Case Specification Document §4.7).</summary>
public enum SubscriptionStatus
{
    /// <summary>Paid, or granted: the account syncs within its plan.</summary>
    Active = 1,

    /// <summary>A renewal payment failed and the provider is retrying it: the account still syncs (UC-75 AF-05).</summary>
    PastDue = 2,

    /// <summary>
    ///     Cancelled for the end of the period paid: the plan holds until the provider ends the subscription (UC-74
    ///     AF-01).
    /// </summary>
    Cancelled = 3,

    /// <summary>Over: the server accepts no uploads and deletes the vault after its retention (UC-76).</summary>
    Ended = 4,

    /// <summary>
    ///     The provider suspended it for a payment still unpaid: the server accepts no uploads until it is paid, and the
    ///     vault keeps no deletion date, since the subscription has not ended.
    /// </summary>
    Unpaid = 5
}
