using System.Text.RegularExpressions;

namespace BookingService.Domain.Venues;

/// <summary>Validation for stable seat and zone identifiers received from VenueService.</summary>
public static class VenueIdentifier
{
    private static readonly Regex Pattern = new("\\A[A-Za-z0-9_-]{1,64}\\z", RegexOptions.CultureInvariant);

    public static void Validate(string value, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(value, parameterName);
        if (!Pattern.IsMatch(value))
        {
            throw new ArgumentException("Venue identifiers must contain 1 to 64 ASCII letters, digits, underscores, or hyphens.", parameterName);
        }
    }
}
