using BookingService.Application.EventSeats.Queries;
using BookingService.Application.Tests.EventSeats.Fakes;
using BookingService.Domain.EventSeats;

namespace BookingService.Application.Tests.EventSeats.Queries;

public class GetTicketByCodeHandlerTests
{
    private static readonly Guid EventId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private const string ZoneId = "zone_main";
    private const string VenueSeatId = "seat_A-1";

    [Fact]
    public async Task Returns_the_ticket_with_its_seat_number()
    {
        var seat = EventSeat.CreateAvailable(EventId, VenueSeatId, ZoneId, "1", "A");
        var repository = new FakeEventSeatRepository(seat);
        var code = repository.AddSale(seat).Ticket.TicketCode;

        var ticket = await Handler(repository).HandleAsync(new($" {code} "), CancellationToken.None);

        Assert.NotNull(ticket);
        Assert.Equal(seat.Id, ticket.EventSeatId);
        Assert.Equal(EventId, ticket.EventId);
        Assert.Equal("1", ticket.SeatNumber);
        Assert.Equal("A", ticket.Row);
        Assert.Equal("Jane Doe", ticket.HolderName);
        Assert.Equal(code, ticket.TicketCode);
    }

    [Fact]
    public async Task Unknown_code_returns_null()
    {
        var ticket = await Handler(new FakeEventSeatRepository()).HandleAsync(new("TK-unknown"), CancellationToken.None);

        Assert.Null(ticket);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Blank_code_returns_null(string code)
    {
        var ticket = await Handler(new FakeEventSeatRepository()).HandleAsync(new(code), CancellationToken.None);

        Assert.Null(ticket);
    }

    private static GetTicketByCodeHandler Handler(FakeEventSeatRepository repository) =>
        new(repository);
}
