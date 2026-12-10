using BookingService.Domain.Events;
using BookingService.Domain.EventSeats;

namespace BookingService.Domain.Tests.Events;

public class EventTests
{
    private static readonly DateTime SalesStart = new(2026, 12, 1, 16, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime SalesEnd = new(2026, 12, 19, 23, 0, 0, DateTimeKind.Utc);

    private static readonly Event OnSaleInDecember = new(
        Guid.Parse("11111111-1111-1111-1111-111111111111"),
        1,
        "Rock Fest",
        "The Rockers",
        Guid.Parse("22222222-2222-2222-2222-222222222222"),
        1,
        new DateTime(2026, 12, 20, 2, 0, 0, DateTimeKind.Utc),
        SalesStart,
        SalesEnd,
        [new EventZone("zone-a", "General", 50_000)]);

    [Fact]
    public void Before_the_window_sales_are_not_open()
    {
        Assert.Equal(EventSalesState.NotOpen, OnSaleInDecember.SalesStateAt(SalesStart.AddTicks(-1)));
    }

    [Fact]
    public void Sales_open_at_the_first_instant_of_the_window()
    {
        Assert.Equal(EventSalesState.Open, OnSaleInDecember.SalesStateAt(SalesStart));
    }

    [Fact]
    public void Inside_the_window_the_event_is_on_sale()
    {
        Assert.Equal(EventSalesState.Open, OnSaleInDecember.SalesStateAt(SalesEnd.AddTicks(-1)));
    }

    [Fact]
    public void Sales_close_at_the_end_of_the_window()
    {
        Assert.Equal(EventSalesState.Closed, OnSaleInDecember.SalesStateAt(SalesEnd));
    }

    [Fact]
    public void After_the_window_sales_are_closed()
    {
        Assert.Equal(EventSalesState.Closed, OnSaleInDecember.SalesStateAt(SalesEnd.AddDays(1)));
    }

    [Fact]
    public void A_seat_zone_is_priced_by_the_event_zone_with_the_same_id()
    {
        Assert.Equal(new EventZone("zone-a", "General", 50_000), OnSaleInDecember.ZoneOf("zone-a"));
    }

    [Theory]
    [InlineData("zone-b")]
    [InlineData("ZONE-A")] // VenueService's ids are compared as they are.
    public void A_seat_zone_without_a_matching_event_zone_has_no_price(string venueZoneId)
    {
        Assert.Null(OnSaleInDecember.ZoneOf(venueZoneId));
    }

    [Fact]
    public void The_total_price_of_seats_is_the_sum_of_their_zone_prices()
    {
        var @event = OnSaleInDecember with
        {
            Zones = [new EventZone("zone-a", "General", 50_000), new EventZone("zone-vip", "VIP", 5_000_000)]
        };

        var total = @event.TotalPriceOf(
        [
            Seat(@event.Id, "zone-a", "1"),
            Seat(@event.Id, "zone-a", "2"),
            Seat(@event.Id, "zone-vip", "3")
        ]);

        Assert.Equal(5_100_000, total);
    }

    [Fact]
    public void A_seat_of_an_unpriced_zone_cannot_be_charged()
    {
        Assert.Throws<InvalidOperationException>(() =>
            OnSaleInDecember.TotalPriceOf([Seat(OnSaleInDecember.Id, "zone-b", "1")]));
    }

    [Fact]
    public void A_seat_of_another_event_cannot_be_charged()
    {
        Assert.Throws<InvalidOperationException>(() =>
            OnSaleInDecember.TotalPriceOf([Seat(Guid.NewGuid(), "zone-a", "1")]));
    }

    private static EventSeat Seat(Guid eventId, string zoneId, string label) =>
        EventSeat.CreateAvailable(eventId, $"seat-{label}", zoneId, label);
}
