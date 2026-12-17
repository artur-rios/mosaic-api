namespace ArturRios.Mosaic.Domain.Enums;

/// <summary>Where an account's subscription comes from (System Requirements Document §4.9).</summary>
public enum SubscriptionSource
{
    /// <summary>Paid through the payment provider (UC-72), and changed only by its events (UC-75, BR-67).</summary>
    Paid = 1,

    /// <summary>Granted by the Owner, until a date or with no end (UC-77, FR-BL-11).</summary>
    Grant = 2
}
