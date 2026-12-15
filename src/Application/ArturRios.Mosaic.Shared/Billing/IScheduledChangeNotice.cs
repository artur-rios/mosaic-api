using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Shared.Payments;

namespace ArturRios.Mosaic.Shared.Billing;

/// <summary>
///     Tells Paddle to bill a subscription's scheduled change from its renewal (UC-73 step 3, AF-01): shortly before the
///     renewal, from the daily job, or at once when the change is scheduled that close to it. Paddle replaces the price
///     without billing anything now, and keeps the renewal date when the period changes.
/// </summary>
/// <remarks>
///     The subscription is marked as told (<see cref="Subscription.ScheduledSentAt" />) and saved before Paddle is asked,
///     so an answer lost on the way still holds the plan paid for until the renewal (UC-75); the mark is cleared only when
///     Paddle refuses, and asking again is harmless. Paddle's renewal lock is no refusal: the change missed this renewal,
///     and the notification of the renewal moves it to the next.
/// </remarks>
public interface IScheduledChangeNotice
{
    /// <summary>
    ///     Tells Paddle of <paramref name="subscription" />'s scheduled change, saving the subscription. Answers Paddle's
    ///     answer; <see langword="null" /> when there was nothing to tell, or the mark could not be saved, so Paddle was not
    ///     asked.
    /// </summary>
    Task<PaddleUpdate?> SendAsync(Subscription subscription, CancellationToken cancellationToken);
}
