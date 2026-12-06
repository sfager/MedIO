using MedIO.Mllp.Configuration;
using MedIO.Mllp.Parsing;

namespace MedIO.Mllp.Server;

/// <summary>
/// Picks the feed for a message on one listener by MSH-9, plus MSH-3/MSH-4 when feeds constrain the sender.
/// The most specific match wins: sender constraints first, then an exact type over a code-only type over <c>*</c>.
/// </summary>
internal sealed class MllpFeedRouter
{
    private const int SenderConstraintScore = 10;

    private readonly IReadOnlyList<MllpFeedSettings> _feeds;

    public MllpFeedRouter(IReadOnlyList<MllpFeedSettings> feeds)
    {
        ArgumentNullException.ThrowIfNull(feeds);
        _feeds = feeds;
    }

    /// <summary>Returns the best-matching feed, or <see langword="null"/> when none matches.</summary>
    public MllpFeedSettings? Match(Hl7Header header)
    {
        ArgumentNullException.ThrowIfNull(header);
        MllpFeedSettings? best = null;
        var bestScore = -1;
        foreach (var feed in _feeds)
        {
            var score = Score(feed, header);
            if (score > bestScore)
            {
                best = feed;
                bestScore = score;
            }
        }

        return best;
    }

    private static int Score(MllpFeedSettings feed, Hl7Header header)
    {
        var score = 0;
        if (feed.SendingApplication is { } app)
        {
            if (!FirstComponentEquals(header.SendingApplication, app, header))
            {
                return -1;
            }

            score += SenderConstraintScore;
        }

        if (feed.SendingFacility is { } facility)
        {
            if (!FirstComponentEquals(header.SendingFacility, facility, header))
            {
                return -1;
            }

            score += SenderConstraintScore;
        }

        var best = -1;
        foreach (var pattern in feed.MessageTypes)
        {
            best = Math.Max(best, TypeScore(pattern, header));
        }

        return best < 0 ? -1 : score + best;
    }

    /// <summary>0 for <c>*</c>, 1 for a message code (with or without <c>^*</c>), 2 for code and trigger event; -1 for no match.</summary>
    private static int TypeScore(string pattern, Hl7Header header)
    {
        if (pattern == "*")
        {
            return 0;
        }

        var parts = pattern.Split('^');
        if (header.MessageCode.Length == 0 || !string.Equals(parts[0], header.MessageCode, StringComparison.OrdinalIgnoreCase))
        {
            return -1;
        }

        if (parts.Length == 1 || parts[1] == "*")
        {
            return 1;
        }

        return string.Equals(parts[1], header.TriggerEvent, StringComparison.OrdinalIgnoreCase) ? 2 : -1;
    }

    private static bool FirstComponentEquals(string field, string expected, Hl7Header header)
    {
        var separator = header.EncodingCharacters.Length > 0 ? header.EncodingCharacters[0] : '^';
        var end = field.IndexOf(separator, StringComparison.Ordinal);
        var first = end < 0 ? field : field[..end];
        return string.Equals(first, expected, StringComparison.OrdinalIgnoreCase);
    }
}
