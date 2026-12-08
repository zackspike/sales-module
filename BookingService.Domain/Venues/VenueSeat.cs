namespace BookingService.Domain.Venues;

/// <summary>
/// Represents a physical seat in a venue, in the booking domain.
/// The shared seat model agreed with VenueService.
/// </summary>
public sealed record VenueSeat
{
    public string Id { get; }
    public string? ZoneId { get; }
    public string Label { get; }
    /// <summary>Row label, e.g. "A"; null for a seat outside a row, as VenueService's map allows.</summary>
    public string? Row { get; }
    public VenueSeat(string id, string? zoneId, string label, string? row)
    {
        VenueIdentifier.Validate(id, nameof(id));
        if (zoneId is not null)
        {
            VenueIdentifier.Validate(zoneId, nameof(zoneId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        if (row is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(row);
        }

        Id = id;
        ZoneId = zoneId;
        Label = label;
        Row = row;
    }
}
