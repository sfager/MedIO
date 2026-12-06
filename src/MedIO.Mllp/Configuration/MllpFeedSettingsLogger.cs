using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MedIO.Mllp.Configuration;

/// <summary>Logs each feed's resolved settings at startup, so the effective value behind four layers is visible.</summary>
internal sealed partial class MllpFeedSettingsLogger : IHostedService
{
    private readonly IMllpFeedCatalog _catalog;
    private readonly ILogger<MllpFeedSettingsLogger> _logger;

    public MllpFeedSettingsLogger(IMllpFeedCatalog catalog, ILogger<MllpFeedSettingsLogger> logger)
    {
        _catalog = catalog;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        foreach (var feed in _catalog.Feeds)
        {
            LogResolvedSettings(feed.PartnerName, feed.FeedName, feed);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Information, Message = "Resolved MLLP settings for {Partner}/{Feed}: {Settings}")]
    private partial void LogResolvedSettings(string partner, string feed, MllpFeedSettings settings);
}
