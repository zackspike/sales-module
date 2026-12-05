using System.Text.Json;
using BookingService.Domain.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BookingService.Infrastructure.Persistence.Configurations;

public class EventConfiguration : IEntityTypeConfiguration<Event>
{
    public const int MaxTextLength = 200;

    private static readonly JsonSerializerOptions ZonesJson = new(JsonSerializerDefaults.Web);

    public void Configure(EntityTypeBuilder<Event> builder)
    {
        builder.ToTable("events");

        builder.HasKey(e => e.Id);

        builder.Property(e => e.Version)
            .IsRequired();

        builder.Property(e => e.Name)
            .IsRequired()
            .HasMaxLength(MaxTextLength);

        builder.Property(e => e.Artist)
            .IsRequired()
            .HasMaxLength(MaxTextLength);

        builder.Property(e => e.VenueId)
            .IsRequired();

        builder.Property(e => e.VenueMapVersion)
            .IsRequired();

        builder.Property(e => e.StartsAtUtc)
            .IsRequired();

        builder.Property(e => e.SalesStartAtUtc)
            .IsRequired();

        builder.Property(e => e.SalesEndAtUtc)
            .IsRequired();

        // The whole event is replaced on every change, so its zones are one jsonb value rather than a table.
        builder.Property(e => e.Zones)
            .IsRequired()
            .HasColumnType("jsonb")
            .HasConversion(
                zones => SerializeZones(zones),
                json => DeserializeZones(json),
                new ValueComparer<IReadOnlyList<EventZone>>(
                    (left, right) => left!.SequenceEqual(right!),
                    zones => zones.Aggregate(0, (hash, zone) => HashCode.Combine(hash, zone)),
                    zones => zones.ToList()));
    }

    /// <summary>The <c>Zones</c> column's JSON, also for SQL that writes the column directly.</summary>
    public static string SerializeZones(IReadOnlyList<EventZone> zones) => JsonSerializer.Serialize(zones, ZonesJson);

    private static IReadOnlyList<EventZone> DeserializeZones(string json) =>
        JsonSerializer.Deserialize<List<EventZone>>(json, ZonesJson) ?? [];
}
