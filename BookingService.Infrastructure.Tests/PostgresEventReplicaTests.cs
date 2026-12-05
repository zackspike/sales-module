using BookingService.Domain.Events;
using BookingService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BookingService.Infrastructure.Tests;

[Collection(PostgresCollection.Name)]
public sealed class PostgresEventReplicaTests : IDisposable
{
    private readonly DbContextOptions<BookingDbContext> _options;
    private readonly List<Guid> _eventIds = [];

    public PostgresEventReplicaTests(PostgresFixture postgres)
    {
        _options = postgres.Options;
    }

    public void Dispose()
    {
        using var db = new BookingDbContext(_options);
        db.Events.Where(e => _eventIds.Contains(e.Id)).ExecuteDelete();
    }

    [Fact]
    public async Task A_name_of_200_characters_is_stored_even_when_it_has_more_UTF16_units()
    {
        var @event = NewEvent(1, EventLifecycleMessageTests.Emojis(200));

        Assert.True(await UpsertAsync(@event));

        var stored = await FindAsync(@event.Id);
        Assert.Equal(@event.Name, stored.Name);
        Assert.Equal(@event.Zones, stored.Zones);
    }

    [Fact]
    public async Task A_newer_version_replaces_the_copy_and_a_repeated_or_older_one_changes_nothing()
    {
        var first = NewEvent(2, "Version 2");
        Assert.True(await UpsertAsync(first));

        Assert.False(await UpsertAsync(first with { Name = "Repeated version 2" }));
        Assert.False(await UpsertAsync(first with { Version = 1, Name = "Version 1" }));
        Assert.Equal("Version 2", (await FindAsync(first.Id)).Name);

        Assert.True(await UpsertAsync(first with { Version = 3, Name = "Version 3", Zones = [] }));
        var stored = await FindAsync(first.Id);
        Assert.Equal(3, stored.Version);
        Assert.Equal("Version 3", stored.Name);
        Assert.Empty(stored.Zones);
    }

    private Event NewEvent(long version, string name)
    {
        var id = Guid.NewGuid();
        _eventIds.Add(id);
        return new Event(
            id,
            version,
            name,
            "Fuerza Regida",
            Guid.NewGuid(),
            2,
            new DateTime(2026, 12, 20, 3, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 12, 1, 16, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 12, 19, 23, 0, 0, DateTimeKind.Utc),
            [new EventZone("z-pit", "Pit", 65000)]);
    }

    private async Task<bool> UpsertAsync(Event @event)
    {
        await using var db = new BookingDbContext(_options);
        return await new PostgresEventReplica(db).UpsertAsync(@event, CancellationToken.None);
    }

    private async Task<Event> FindAsync(Guid id)
    {
        await using var db = new BookingDbContext(_options);
        return await db.Events.AsNoTracking().SingleAsync(e => e.Id == id);
    }
}
