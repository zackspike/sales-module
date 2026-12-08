using System.Collections.Concurrent;
using System.Threading.Channels;

namespace BookingService.Infrastructure.Messaging;

public sealed class EventInventoryBuildQueue
{
    private readonly Channel<Guid> _channel = Channel.CreateUnbounded<Guid>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly ConcurrentDictionary<Guid, byte> _queued = new();

    public bool Enqueue(Guid eventId)
    {
        if (!_queued.TryAdd(eventId, 0))
        {
            return false;
        }

        if (_channel.Writer.TryWrite(eventId))
        {
            return true;
        }

        _queued.TryRemove(eventId, out _);
        return false;
    }

    public async IAsyncEnumerable<Guid> ReadAllAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var eventId in _channel.Reader.ReadAllAsync(cancellationToken))
        {
            _queued.TryRemove(eventId, out _);
            yield return eventId;
        }
    }
}
