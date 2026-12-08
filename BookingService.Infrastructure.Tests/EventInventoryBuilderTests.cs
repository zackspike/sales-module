using BookingService.Application;
using BookingService.Application.Abstractions;
using BookingService.Application.EventSeats.Commands;
using BookingService.Domain.Events;
using BookingService.Domain.EventSeats;
using BookingService.Domain.Venues;
using BookingService.Infrastructure.Caching;
using BookingService.Infrastructure.Messaging;
using BookingService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace BookingService.Infrastructure.Tests;

public class EventInventoryBuilderTests
{
    [Fact]
    public async Task Initial_scan_builds_inventory_and_marks_the_source_map()
    {
        var @event = InMemoryEventCatalog.DefaultEvent;
        var catalog = new InMemoryEventCatalog();
        var repository = new InMemoryEventSeatRepository(seedDefaultInventory: true);
        var mapSource = new TestVenueMapSource(new VenueMap(
            @event.VenueId.ToString(),
            @event.VenueMapVersion,
            [InMemoryDefaultInventory.DefaultZoneId],
            [new VenueSeat("remote-seat-1", InMemoryDefaultInventory.DefaultZoneId, "1", "A")]));
        var cache = new CountingCache();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplication();
        services.AddSingleton<IEventCatalog>(catalog);
        services.AddSingleton<IEventSeatRepository>(repository);
        services.AddSingleton<IVenueMapSource>(mapSource);
        services.AddSingleton<IEventSeatsCache>(cache);
        services.AddSingleton<EventInventoryBuildQueue>();
        services.AddScoped<BuildEventInventoryHandler>();
        services.AddHostedService<EventInventoryBuilder>();
        await using var provider = services.BuildServiceProvider();
        var worker = provider.GetServices<Microsoft.Extensions.Hosting.IHostedService>()
            .OfType<EventInventoryBuilder>()
            .Single();

        await worker.StartAsync(CancellationToken.None);
        try
        {
            await cache.Invalidated.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var snapshot = await repository.GetInventorySnapshotAsync(@event.Id, CancellationToken.None);
            Assert.Equal(new EventInventorySnapshot(@event.Id, @event.VenueId, @event.VenueMapVersion), snapshot);
            Assert.Equal("remote-seat-1", Assert.Single(await repository.GetByEventAsync(@event.Id, CancellationToken.None)).VenueSeatId);
            Assert.Equal(1, cache.InvalidateCalls);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Collection(PostgresCollection.Name)]
    public sealed class EventInventoryPostgresRebuildTests(PostgresFixture postgres)
    {
        [Fact]
        public async Task Rebuild_replaces_seats_and_snapshot_atomically_in_multiple_batches()
        {
            var eventId = Guid.NewGuid();
            var venueId = Guid.NewGuid();
            var @event = new Event(
                eventId,
                2,
                "Inventory rebuild",
                "Artist",
                venueId,
                2,
                DateTime.UtcNow.AddDays(30),
                DateTime.UtcNow.AddDays(1),
                DateTime.UtcNow.AddDays(31),
                [new EventZone("zone-a", "A", 500)]);
            var oldSeat = EventSeat.CreateAvailable(eventId, "old-seat", "zone-a", "A-OLD");
            var mapSeats = Enumerable.Range(1, 1201)
                .Select(number => new VenueSeat(
                    $"remote-seat-{number}",
                    "zone-a",
                    number.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "A"))
                .ToArray();
            var mapSource = new PostgresTestVenueMapSource(
                new VenueMap(venueId.ToString(), 2, ["zone-a"], mapSeats));
            var cache = new PostgresTestCache();

            await using var db = new BookingDbContext(postgres.Options);
            db.Events.Add(@event);
            db.EventSeats.Add(oldSeat);
            db.EventInventorySnapshots.Add(new(eventId, venueId, 1));
            await db.SaveChangesAsync();

            try
            {
                var repository = new PostgresEventSeatRepository(db);
                var handler = new BuildEventInventoryHandler(
                    new PostgresEventCatalog(db),
                    repository,
                    mapSource,
                    cache,
                    NullLogger<BuildEventInventoryHandler>.Instance);

                var status = await handler.HandleAsync(eventId, CancellationToken.None);

                Assert.Equal(BuildEventInventoryStatus.Built, status);
                var seats = await db.EventSeats.AsNoTracking().Where(seat => seat.EventId == eventId).ToListAsync();
                Assert.Equal(1201, seats.Count);
                Assert.DoesNotContain(seats, seat => seat.VenueSeatId == "old-seat");
                Assert.Equal("1", seats.Single(seat => seat.VenueSeatId == "remote-seat-1").Label);
                Assert.Equal("A", seats.Single(seat => seat.VenueSeatId == "remote-seat-1").Row);
                Assert.Equal(
                    new EventInventorySnapshot(eventId, venueId, 2),
                    await db.EventInventorySnapshots.AsNoTracking().SingleAsync(snapshot => snapshot.EventId == eventId));
                Assert.Equal(1, cache.InvalidateCalls);
            }
            finally
            {
                await db.EventInventorySnapshots.Where(snapshot => snapshot.EventId == eventId).ExecuteDeleteAsync();
                await db.EventSeats.Where(seat => seat.EventId == eventId).ExecuteDeleteAsync();
                await db.Events.Where(eventRow => eventRow.Id == eventId).ExecuteDeleteAsync();
            }
        }

        private sealed class PostgresTestVenueMapSource(VenueMap map) : IVenueMapSource
        {
            public Task<VenueMap?> GetMapAsync(Guid venueId, int version, CancellationToken cancellationToken) =>
                Task.FromResult<VenueMap?>(map);
        }

        private sealed class PostgresTestCache : IEventSeatsCache
        {
            public int InvalidateCalls { get; private set; }

            public Task<IReadOnlyList<BookingService.Application.EventSeats.ReadModels.EventSeatAvailability>?> GetAsync(
                Guid eventId,
                CancellationToken cancellationToken) =>
                Task.FromResult<IReadOnlyList<BookingService.Application.EventSeats.ReadModels.EventSeatAvailability>?>(null);

            public Task SetAsync(
                Guid eventId,
                IReadOnlyList<BookingService.Application.EventSeats.ReadModels.EventSeatAvailability> seats,
                CancellationToken cancellationToken) =>
                Task.CompletedTask;

            public Task InvalidateAsync(Guid eventId, CancellationToken cancellationToken)
            {
                InvalidateCalls++;
                return Task.CompletedTask;
            }
        }
    }

    [Fact]
    public async Task Queue_deduplicates_an_event_until_the_queued_item_is_read()
    {
        var queue = new EventInventoryBuildQueue();
        var eventId = Guid.NewGuid();

        Assert.True(queue.Enqueue(eventId));
        Assert.False(queue.Enqueue(eventId));

        using var cancellation = new CancellationTokenSource();
        await using var events = queue.ReadAllAsync(cancellation.Token).GetAsyncEnumerator();
        Assert.True(await events.MoveNextAsync());
        Assert.Equal(eventId, events.Current);
        Assert.True(queue.Enqueue(eventId));
        cancellation.Cancel();
    }

    private sealed class TestVenueMapSource(VenueMap map) : IVenueMapSource
    {
        public Task<VenueMap?> GetMapAsync(Guid venueId, int version, CancellationToken cancellationToken)
        {
            return Task.FromResult<VenueMap?>(map);
        }
    }

    private sealed class CountingCache : IEventSeatsCache
    {
        public int InvalidateCalls { get; private set; }
        public TaskCompletionSource<bool> Invalidated { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IReadOnlyList<BookingService.Application.EventSeats.ReadModels.EventSeatAvailability>?> GetAsync(
            Guid eventId,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BookingService.Application.EventSeats.ReadModels.EventSeatAvailability>?>(null);

        public Task SetAsync(
            Guid eventId,
            IReadOnlyList<BookingService.Application.EventSeats.ReadModels.EventSeatAvailability> seats,
            CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task InvalidateAsync(Guid eventId, CancellationToken cancellationToken)
        {
            InvalidateCalls++;
            Invalidated.TrySetResult(true);
            return Task.CompletedTask;
        }
    }
}
