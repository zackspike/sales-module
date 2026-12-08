using BookingService.Domain.Events;
using BookingService.Domain.EventSeats;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BookingService.Infrastructure.Persistence.Configurations;

public class EventSeatConfiguration : IEntityTypeConfiguration<EventSeat>
{
    public void Configure(EntityTypeBuilder<EventSeat> builder)
    {
        builder.ToTable("event_seats");

        builder.HasKey(e => e.Id);

        builder.Property(e => e.EventId)
            .IsRequired();

        builder.HasOne<Event>()
            .WithMany()
            .HasForeignKey(e => e.EventId)
            .OnDelete(DeleteBehavior.Restrict);

        // Lengths of VenueService's map format: ids ^[A-Za-z0-9_-]{1,64}$, label and row up to 32 characters.
        builder.Property(e => e.VenueSeatId)
            .IsRequired()
            .HasMaxLength(64);

        builder.Property(e => e.ZoneId)
            .IsRequired()
            .HasMaxLength(64);

        builder.Property(e => e.Label)
            .IsRequired()
            .HasMaxLength(32);

        builder.Property(e => e.Row)
            .HasMaxLength(32);

        builder.Property(e => e.Status)
            .IsRequired()
            .HasConversion<string>()
            .HasMaxLength(30);

        builder.HasIndex(e => new { e.EventId, e.VenueSeatId })
            .IsUnique();

        builder.Property<uint>("xmin")
            .HasColumnName("xmin")
            .HasColumnType("xid")
            .ValueGeneratedOnAddOrUpdate()
            .IsConcurrencyToken();
    }
}
