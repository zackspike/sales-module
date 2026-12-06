using BookingService.Domain.EventSeats;
using BookingService.Domain.Purchases;

namespace BookingService.Application.Tests.EventSeats.Fakes;

public static class TestPurchases
{
    /// <summary>An unexpired purchase of the seat's event that holds <paramref name="seat"/>, so it can sell it.</summary>
    public static PurchaseSession Holding(EventSeat seat)
    {
        var nowUtc = DateTime.UtcNow;
        var purchase = PurchaseSession.Start(seat.EventId, "Jane Doe", "jane@example.com", nowUtc, TimeSpan.FromMinutes(10));
        purchase.Hold(seat.EventId, seat.Id, maxSeats: 1, nowUtc);
        return purchase;
    }
}
