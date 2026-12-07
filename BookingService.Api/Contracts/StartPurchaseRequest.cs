namespace BookingService.Api.Contracts;

/// <summary>
/// Body of POST /purchase. The purchase is tied to the event from the moment it is created.
/// </summary>
/// <param name="EventId">Event the purchase is for. Only seats of this event can be held.</param>
/// <param name="Name">Name of the buyer (max 64 characters).</param>
/// <param name="Email">Email of the buyer (max 254 characters).</param>
public sealed record StartPurchaseRequest(Guid EventId, string Name, string Email);
