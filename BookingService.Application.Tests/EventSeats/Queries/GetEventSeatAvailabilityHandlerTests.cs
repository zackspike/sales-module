using BookingService.Application.EventSeats.Queries;
using BookingService.Application.EventSeats.ReadModels;
using BookingService.Application.Tests.EventSeats.Fakes;
using BookingService.Domain.EventSeats;
using BookingService.Domain.Venues;

namespace BookingService.Application.Tests.EventSeats.Queries;

public class GetEventSeatAvailabilityHandlerTests
{
    private static readonly Guid EventId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private const string ZoneId = "floor";
    private const string VenueSeatId = "s-a-1";

    [Theory]
    [InlineData(false, false, EventSeatAvailabilityStatus.Available)]
    [InlineData(false, true, EventSeatAvailabilityStatus.Reserved)]
    [InlineData(true, false, EventSeatAvailabilityStatus.Sold)]
    [InlineData(true, true, EventSeatAvailabilityStatus.Sold)]
    public async Task Returns_status_with_sold_winning_over_lock(
        bool sold,
        bool locked,
        EventSeatAvailabilityStatus expected)
    {
        var seat = EventSeat.CreateAvailable(EventId, VenueSeatId, ZoneId, "A-1", "A");
        if (sold)
        {
            seat.Sell(TestPurchases.Holding(seat), DateTime.UtcNow);
        }

        var locks = new FakeEventSeatLockStore();
        if (locked)
        {
            locks.TryAcquire(seat.Id, "holder", TimeSpan.FromMinutes(10));
        }

        var result = await Handler(seat, locks).HandleAsync(new(EventId, seat.Id), CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(seat.Id, result.EventSeatId);
        Assert.Equal("A-1", result.SeatNumber);
        Assert.Equal(expected, result.Status);
    }

    [Fact]
    public async Task Unknown_event_returns_null()
    {
        var seat = Seat();

        var result = await Handler(seat, new FakeEventSeatLockStore()).HandleAsync(new(Guid.NewGuid(), seat.Id), CancellationToken.None);

        Assert.Null(result);
    }

    [Fact]
    public async Task Unknown_seat_returns_null()
    {
        var result = await Handler(Seat(), new FakeEventSeatLockStore()).HandleAsync(new(EventId, Guid.NewGuid()), CancellationToken.None);

        Assert.Null(result);
    }


    [Fact]
    public async Task The_seat_carries_its_row_and_its_zone_name_and_price_for_the_event()
    {
        var priced = Seat();
        var unpriced = EventSeat.CreateAvailable(EventId, "s-box", "box", "7", null);

        var pricedResult = await Handler(priced, new FakeEventSeatLockStore()).HandleAsync(new(EventId, priced.Id), CancellationToken.None);
        var unpricedResult = await Handler(unpriced, new FakeEventSeatLockStore()).HandleAsync(new(EventId, unpriced.Id), CancellationToken.None);

        Assert.Equal(("A", "floor", "Floor", 65_000L), (pricedResult!.Row, pricedResult.ZoneId, pricedResult.ZoneName, pricedResult.Price));
        Assert.Equal((null, "box", null, null), (unpricedResult!.Row, unpricedResult.ZoneId, unpricedResult.ZoneName, unpricedResult.Price));
    }

    private static EventSeat Seat() => EventSeat.CreateAvailable(EventId, VenueSeatId, ZoneId, "A-1", "A");

    private static GetEventSeatAvailabilityHandler Handler(
        EventSeat seat,
        FakeEventSeatLockStore locks) =>
        new(
            new FakeEventSeatRepository(seat),
            new FakeEventCatalog(EventId),
            locks);
}
