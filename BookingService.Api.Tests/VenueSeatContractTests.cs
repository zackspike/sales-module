using System.Text.Json;
using BookingService.Api.Contracts;
using BookingService.Application.EventSeats.ReadModels;
using BookingService.Application.Purchases.ReadModels;

namespace BookingService.Api.Tests;

public sealed class VenueSeatContractTests
{
    [Fact]
    public void Seat_number_contract_property_still_contains_the_seat_label()
    {
        var soldAt = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
        var ticket = new IssuedTicket(Guid.NewGuid(), Guid.NewGuid(), "A-1 label", "A", "Buyer", "buyer@example.com", "TK-code", soldAt);
        var ticketResponse = TicketResponse.From(ticket);
        var detailsResponse = TicketDetailsResponse.From(ticket);
        var reservationResponse = SeatReservationResponse.From(new HeldEventSeat(
            Guid.NewGuid(), Guid.NewGuid(), "A-1 label", "A", soldAt.AddMinutes(10)));

        Assert.Equal("A-1 label", ticketResponse.SeatNumber);
        Assert.Equal("A", ticketResponse.Row);
        Assert.Equal("A-1 label", detailsResponse.SeatNumber);
        Assert.Equal("A", detailsResponse.Row);
        Assert.Equal("A-1 label", reservationResponse.SeatNumber);
        Assert.Equal("A", reservationResponse.Row);

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(ticketResponse, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        Assert.Equal("A-1 label", json.RootElement.GetProperty("seatNumber").GetString());
        Assert.Equal("A", json.RootElement.GetProperty("row").GetString());
        Assert.False(json.RootElement.TryGetProperty("venueSeatId", out _));

        using var detailsJson = JsonDocument.Parse(JsonSerializer.Serialize(detailsResponse, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        Assert.Equal("A-1 label", detailsJson.RootElement.GetProperty("seatNumber").GetString());
        Assert.Equal("A", detailsJson.RootElement.GetProperty("row").GetString());

        using var reservationJson = JsonDocument.Parse(JsonSerializer.Serialize(reservationResponse, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        Assert.Equal("A-1 label", reservationJson.RootElement.GetProperty("seatNumber").GetString());
        Assert.Equal("A", reservationJson.RootElement.GetProperty("row").GetString());
    }
}
