using MedIO.Mllp.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MedIO.Mllp.Stores.ServiceBus;

/// <summary>
/// Housekeeping for the queue: optionally provisions it at startup, then purges dead letters older than the retention period on a timer.
/// Dead letters never expire on their own, so without this job they would keep patient data indefinitely.
/// </summary>
internal sealed partial class ServiceBusMaintenanceService : BackgroundService
{
    private readonly IServiceBusTransport _transport;
    private readonly MllpServiceBusStoreOptions _options;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;

    public ServiceBusMaintenanceService(IServiceBusTransport transport, MllpServiceBusStoreOptions options, ILogger<ServiceBusMaintenanceService> logger, TimeProvider? time = null)
    {
        _transport = transport;
        _options = options;
        _logger = logger;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Provisions the queue first (a failure stops the host from starting), then runs the purge loop.</summary>
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        if (_options.ProvisionQueue)
        {
            await _transport.ProvisionQueueAsync(cancellationToken).ConfigureAwait(false);
            Provisioned(_logger, _options.QueueName);
        }

        await base.StartAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Purges once. Returns how many dead letters were removed.</summary>
    internal async Task<int> PurgeOnceAsync(CancellationToken cancellationToken)
    {
        var cutoff = _time.GetUtcNow() - _options.Retention;
        var purged = await _transport.PurgeDeadLettersAsync(cutoff, cancellationToken).ConfigureAwait(false);
        if (purged > 0)
        {
            MllpTelemetry.StorePurged.Add(purged, new KeyValuePair<string, object?>("mllp.store", "servicebus"), new KeyValuePair<string, object?>("mllp.kind", "dead_letter"));
            Purged(_logger, purged, _options.QueueName);
        }

        return purged;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_options.PurgeInterval, _time);
        try
        {
            do
            {
                try
                {
                    await PurgeOnceAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    PurgeFailed(_logger, ex, _options.QueueName);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Service Bus queue {Queue} provisioned (sessions, duplicate detection, time-to-live)")]
    private static partial void Provisioned(ILogger logger, string queue);

    [LoggerMessage(Level = LogLevel.Information, Message = "Purged {Count} dead-lettered message(s) older than the retention period from {Queue}")]
    private static partial void Purged(ILogger logger, int count, string queue);

    [LoggerMessage(Level = LogLevel.Error, Message = "Purging dead letters from {Queue} failed; will try again at the next interval")]
    private static partial void PurgeFailed(ILogger logger, Exception exception, string queue);
}
