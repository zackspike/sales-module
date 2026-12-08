using StackExchange.Redis;

namespace BookingService.Infrastructure.Caching;

/// <summary>
/// Key layout of the booking data kept in Redis.
/// </summary>
internal static class RedisKeys
{
    public static RedisKey SeatLock(Guid eventSeatId) => $"booking:seat-lock:{eventSeatId}";

    public static RedisKey Session(Guid purchaseId) => $"booking:session:{purchaseId}";

    public static RedisKey Idempotency(Guid idempotencyKey) => $"booking:idempotency:{idempotencyKey}";

    // Versioned: the payload gained row, zoneId, zoneName and price, so a pre-v2 copy must not be read.
    public static RedisKey EventSeats(Guid eventId) => $"booking:event:{eventId}:seats:v2";
}
