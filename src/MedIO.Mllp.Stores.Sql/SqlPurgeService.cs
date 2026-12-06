using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MedIO.Mllp.Stores.Sql;

/// <summary>Deletes messages older than the retention period, in small batches, on a timer (hourly by default).</summary>
internal sealed partial class SqlPurgeService : BackgroundService
{
    private readonly SqlMessageStore _store;
    private readonly MllpSqlStoreOptions _options;
    private readonly ILogger _logger;

    public SqlPurgeService(SqlMessageStore store, MllpSqlStoreOptions options, ILogger<SqlPurgeService> logger)
    {
        _store = store;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_options.PurgeInterval);
        try
        {
            do
            {
                try
                {
                    await _store.PurgeAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // A failed purge must not stop the next one, and must not take the host down.
                    PurgeFailed(_logger, ex);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Purging expired messages from the SQL store failed; will try again at the next interval")]
    private static partial void PurgeFailed(ILogger logger, Exception exception);
}
