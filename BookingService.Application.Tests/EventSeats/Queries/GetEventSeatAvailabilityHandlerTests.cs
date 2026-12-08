using BookingService.Application.EventSeats.Queries;
using BookingService.Application.EventSeats.ReadModels;
using BookingService.Application.Tests.EventSeats.Fakes;
using BookingService.Domain.Events;
using BookingService.Domain.EventSeats;
using BookingService.Domain.Venues;

namespace BookingService.Application.Tests.EventSeats.Queries;

public class GetEventSeatAvailabilityHandlerTests
{
    private static readonly Guid EventId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private const string ZoneId = "zone_main";
    private const string VenueSeatId = "seat_A-1";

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
        var seat = EventSeat.CreateAvailable(EventId, VenueSeatId, ZoneId);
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
        Assert.Equal("A", result.Row);
        Assert.Equal(ZoneId, result.ZoneId);
        Assert.Equal("General", result.ZoneName);
        Assert.Equal(50_000, result.Price);
        Assert.Equal(expected, result.Status);
    }

    [Fact]
    public async Task Row_is_null_for_a_seat_outside_a_row()
    {
        var seat = EventSeat.CreateAvailable(EventId, VenueSeatId, ZoneId, "12", row: null);

        var result = await new GetEventSeatAvailabilityHandler(
            new FakeEventSeatRepository(seat),
            new FakeEventCatalog(EventId),
            new FakeEventSeatLockStore(),
            new FakeVenueSeatCatalog())
            .HandleAsync(new(EventId, seat.Id), CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal("12", result.SeatNumber);
        Assert.Null(result.Row);
    }

    [Fact]
    public async Task Seat_without_a_matching_event_zone_has_no_zone_name_or_price()
    {
        var seat = Seat();
        var catalog = new FakeEventCatalog(EventId).With(
            FakeEventCatalog.OnSale(EventId, DateTime.UtcNow) with
            {
                Zones = [new EventZone("another-zone", "Other", 99_900)]
            });

        var result = await Handler(seat, new FakeEventSeatLockStore(), catalog)
            .HandleAsync(new(EventId, seat.Id), CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(ZoneId, result.ZoneId);
        Assert.Null(result.ZoneName);
        Assert.Null(result.Price);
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
    public async Task Missing_venue_seat_throws()
    {
        var seat = EventSeat.CreateAvailable(EventId, "missing-seat", ZoneId);

        await Assert.ThrowsAsync<InvalidOperationException>(() => new GetEventSeatAvailabilityHandler(
            new FakeEventSeatRepository(seat),
            new FakeEventCatalog(EventId),
            new FakeEventSeatLockStore(),
            new FakeVenueSeatCatalog()).HandleAsync(new(EventId, seat.Id), CancellationToken.None));
    }

    private static EventSeat Seat() => EventSeat.CreateAvailable(EventId, VenueSeatId, ZoneId);

    private static GetEventSeatAvailabilityHandler Handler(
        EventSeat seat,
        FakeEventSeatLockStore locks,
        FakeEventCatalog? catalog = null) =>
        new(
            new FakeEventSeatRepository(seat),
            catalog ?? new FakeEventCatalog(EventId),
            locks,
            new FakeVenueSeatCatalog(new VenueSeat(VenueSeatId, ZoneId, "A-1", "A")));
}
