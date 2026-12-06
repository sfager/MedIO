using Microsoft.Extensions.Options;

namespace MedIO.Mllp.Configuration;

/// <summary>The resolved settings of every configured feed.</summary>
public interface IMllpFeedCatalog
{
    /// <summary>All feeds of all partners.</summary>
    IReadOnlyList<MllpFeedSettings> Feeds { get; }

    /// <summary>Gets a feed's resolved settings; names ignore case.</summary>
    /// <exception cref="KeyNotFoundException">The partner or feed is not configured.</exception>
    MllpFeedSettings GetFeed(string partner, string feed);

    /// <summary>Gets a feed's resolved settings, or returns <see langword="false"/> if it is not configured.</summary>
    bool TryGetFeed(string partner, string feed, out MllpFeedSettings settings);
}

internal sealed class MllpFeedCatalog : IMllpFeedCatalog
{
    private readonly Dictionary<string, MllpFeedSettings> _byName = new(StringComparer.OrdinalIgnoreCase);

    public MllpFeedCatalog(IOptions<MllpOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Feeds = MllpSettingsResolver.ResolveAll(options.Value);
        foreach (var feed in Feeds)
        {
            _byName[Key(feed.PartnerName, feed.FeedName)] = feed;
        }
    }

    public IReadOnlyList<MllpFeedSettings> Feeds { get; }

    public MllpFeedSettings GetFeed(string partner, string feed) =>
        TryGetFeed(partner, feed, out var settings)
            ? settings
            : throw new KeyNotFoundException($"No MLLP feed '{partner}/{feed}' is configured.");

    public bool TryGetFeed(string partner, string feed, out MllpFeedSettings settings) =>
        _byName.TryGetValue(Key(partner, feed), out settings!);

    private static string Key(string partner, string feed) => $"{partner}\u0000{feed}";
}
