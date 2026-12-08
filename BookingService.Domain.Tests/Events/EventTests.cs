using BookingService.Domain.Events;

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
}
