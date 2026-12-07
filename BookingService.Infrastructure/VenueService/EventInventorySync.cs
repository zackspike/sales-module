using System.Threading.Channels;
using BookingService.Application.EventSeats.Commands;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BookingService.Infrastructure.VenueService;

/// <summary>
/// Runs <see cref="SyncEventInventoriesHandler"/> when an event is stored (<see cref="Signal"/>) and every
/// <see cref="VenueServiceOptions.SyncInterval"/>, so a VenueService outage delays seats instead of blocking the
/// <c>events.lifecycle</c> consumer.
/// </summary>
public sealed class EventInventorySync : BackgroundService
{
    private readonly Channel<bool> _signals = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly VenueServiceOptions _options;
    private readonly ILogger<EventInventorySync> _logger;

    public EventInventorySync(IServiceScopeFactory scopeFactory, VenueServiceOptions options, ILogger<EventInventorySync> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options;
        _logger = logger;
    }

    /// <summary>Asks for a sync as soon as possible; signals that arrive during one are merged into the next.</summary>
    public void Signal() => _signals.Writer.TryWrite(true);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<SyncEventInventoriesHandler>().HandleAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Building event inventories failed; retrying in {SyncInterval}.", _options.SyncInterval);
            }

            using var wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            wait.CancelAfter(_options.SyncInterval);
            try
            {
                await _signals.Reader.ReadAsync(wait.Token);
            }
            catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
            {
                // The interval passed without a signal.
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
