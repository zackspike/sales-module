using BookingService.Domain.Events;

namespace BookingService.Domain.Tests.Events;

public class EventTests
{
    private static readonly DateTime Opens = new(2026, 12, 1, 16, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Closes = new(2026, 12, 19, 23, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(-1, EventSalesStatus.NotOpen)]
    [InlineData(0, EventSalesStatus.Open)]
    [InlineData(1, EventSalesStatus.Open)]
    public void Sales_open_at_their_start(int ticks, EventSalesStatus expected) =>
        Assert.Equal(expected, Event().SalesStatusAt(Opens.AddTicks(ticks)));

    [Theory]
    [InlineData(-1, EventSalesStatus.Open)]
    [InlineData(0, EventSalesStatus.Closed)]
    [InlineData(1, EventSalesStatus.Closed)]
    public void Sales_close_at_their_end(int ticks, EventSalesStatus expected) =>
        Assert.Equal(expected, Event().SalesStatusAt(Closes.AddTicks(ticks)));

    private static Event Event() => new(
        Guid.NewGuid(), 1, "Event", "Artist", Guid.NewGuid(), 1, Closes.AddDays(1), Opens, Closes, []);
}
