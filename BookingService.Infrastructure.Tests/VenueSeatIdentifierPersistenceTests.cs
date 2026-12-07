using BookingService.Domain.Events;
using BookingService.Domain.EventSeats;
using BookingService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BookingService.Infrastructure.Tests;

[Collection(PostgresCollection.Name)]
public sealed class VenueSeatIdentifierPersistenceTests : IDisposable
{
    private readonly DbContextOptions<BookingDbContext> _options;
    private readonly Guid _eventId = Guid.NewGuid();

    public VenueSeatIdentifierPersistenceTests(PostgresFixture postgres)
    {
        _options = postgres.Options;
    }

    [Fact]
    public async Task String_identifiers_and_label_row_round_trip_in_postgres()
    {
        var now = DateTime.UtcNow;
        var @event = new Event(
            _eventId,
            1,
            "Identifier test",
            "Artist",
            Guid.NewGuid(),
            3,
            now,
            now,
            now.AddDays(1),
            []);
        var seat = EventSeat.CreateAvailable(_eventId, "seat_A-1", "zone_main", "A-1 label", "A");

        await using (var db = new BookingDbContext(_options))
        {
            db.Events.Add(@event);
            db.EventSeats.Add(seat);
            await db.SaveChangesAsync();
        }

        await using (var db = new BookingDbContext(_options))
        {
            var saved = await db.EventSeats.AsNoTracking().SingleAsync(eventSeat => eventSeat.Id == seat.Id);
            Assert.Equal("seat_A-1", saved.VenueSeatId);
            Assert.Equal("zone_main", saved.ZoneId);
            Assert.Equal("A-1 label", saved.Label);
            Assert.Equal("A", saved.Row);
        }
    }

    public void Dispose()
    {
        using var db = new BookingDbContext(_options);
        db.EventSeats.Where(seat => seat.EventId == _eventId).ExecuteDelete();
        db.Events.Where(@event => @event.Id == _eventId).ExecuteDelete();
    }
}
