using BookingService.Domain.Events;
using BookingService.Domain.EventSeats;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BookingService.Infrastructure.Persistence.Configurations;

public sealed class EventInventorySnapshotConfiguration : IEntityTypeConfiguration<EventInventorySnapshot>
{
    public void Configure(EntityTypeBuilder<EventInventorySnapshot> builder)
    {
        builder.ToTable("event_inventory_snapshots");
        builder.HasKey(snapshot => snapshot.EventId);

        builder.Property(snapshot => snapshot.VenueId).IsRequired();
        builder.Property(snapshot => snapshot.VenueMapVersion).IsRequired();
        builder.Property(snapshot => snapshot.PricedZoneIds).IsRequired();

        builder.HasOne<Event>()
            .WithMany()
            .HasForeignKey(snapshot => snapshot.EventId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
