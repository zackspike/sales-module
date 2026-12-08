using BookingService.Application.Abstractions;
using BookingService.Application.EventSeats.Commands;
using BookingService.Infrastructure.VenueService;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BookingService.Infrastructure.Messaging;

public sealed class EventInventoryBuilder : BackgroundService
{
    private static readonly TimeSpan ScanInterval = TimeSpan.FromMinutes(1);
    private readonly EventInventoryBuildQueue _queue;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<EventInventoryBuilder> _logger;
    private DateTimeOffset _retryNotBeforeUtc;

    public EventInventoryBuilder(
        EventInventoryBuildQueue queue,
        IServiceScopeFactory scopeFactory,
        ILogger<EventInventoryBuilder> logger)
    {
        _queue = queue;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(ProcessQueueAsync(stoppingToken), ScanPeriodicallyAsync(stoppingToken));

    private async Task ProcessQueueAsync(CancellationToken cancellationToken)
    {
        await foreach (var eventId in _queue.ReadAllAsync(cancellationToken))
        {
            await BuildOneAsync(eventId, cancellationToken);
        }
    }

    private async Task ScanPeriodicallyAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var events = await scope.ServiceProvider
                    .GetRequiredService<IEventCatalog>()
                    .GetAllAsync(cancellationToken);
                // A show that already started sells nothing more, so its inventory needs no build.
                var nowUtc = DateTime.UtcNow;
                foreach (var @event in events.Where(@event => @event.StartsAtUtc > nowUtc))
                {
                    _queue.Enqueue(@event.Id);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Could not scan events for missing venue inventories.");
            }

            await Task.Delay(ScanInterval, cancellationToken);
        }
    }

    private async Task BuildOneAsync(Guid eventId, CancellationToken cancellationToken)
    {
        if (_retryNotBeforeUtc > DateTimeOffset.UtcNow)
        {
            return;
        }

        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var handler = scope.ServiceProvider.GetRequiredService<BuildEventInventoryHandler>();
            await handler.HandleAsync(eventId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (VenueServiceUnavailableException exception)
        {
            var retryAfter = exception.RetryAfter is { } wait && wait > ScanInterval ? wait : ScanInterval;
            _retryNotBeforeUtc = DateTimeOffset.UtcNow + retryAfter;
            _logger.LogWarning(
                exception,
                "VenueService is unavailable while building event {EventId}'s inventory; retrying no earlier than {RetryAtUtc}.",
                eventId,
                _retryNotBeforeUtc);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Could not build event {EventId}'s venue inventory.", eventId);
        }
    }
}
