using System.Collections.Concurrent;
using MedIO.Mllp.Acks;
using Microsoft.Extensions.Caching.Distributed;

namespace MedIO.Mllp.Storage;

/// <summary>
/// Remembers the ACK code of recently handled messages, so a client retry (its ACK was lost) gets the original ACK
/// code again and the message is not handled twice. Keys are <see cref="StoredMessage.DedupeKey"/>.
/// </summary>
public interface IMllpDedupeCache
{
    /// <summary>Returns the ACK code answered for this key within the window, or <see langword="null"/> if unseen.</summary>
    ValueTask<AckCode?> TryGetAsync(string key, CancellationToken cancellationToken);

    /// <summary>Remembers the ACK code for <paramref name="window"/>.</summary>
    ValueTask SetAsync(string key, AckCode code, TimeSpan window, CancellationToken cancellationToken);
}

/// <summary>Per-process cache. The default; fine for one replica. With several replicas most retries are missed, so use the distributed cache.</summary>
internal sealed class InMemoryDedupeCache : IMllpDedupeCache
{
    private const int SweepEvery = 1024;

    private readonly ConcurrentDictionary<string, (AckCode Code, DateTimeOffset Expires)> _entries = new(StringComparer.Ordinal);
    private readonly TimeProvider _time;
    private int _sets;

    public InMemoryDedupeCache(TimeProvider? time = null) => _time = time ?? TimeProvider.System;

    /// <summary>Entries held, including any that expired but are not swept yet.</summary>
    public int Count => _entries.Count;

    public ValueTask<AckCode?> TryGetAsync(string key, CancellationToken cancellationToken)
    {
        if (_entries.TryGetValue(key, out var entry))
        {
            if (entry.Expires > _time.GetUtcNow())
            {
                return ValueTask.FromResult<AckCode?>(entry.Code);
            }

            _entries.TryRemove(new KeyValuePair<string, (AckCode, DateTimeOffset)>(key, entry));
        }

        return ValueTask.FromResult<AckCode?>(null);
    }

    public ValueTask SetAsync(string key, AckCode code, TimeSpan window, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        _entries[key] = (code, now + window);
        if (Interlocked.Increment(ref _sets) % SweepEvery == 0)
        {
            foreach (var pair in _entries)
            {
                if (pair.Value.Expires <= now)
                {
                    _entries.TryRemove(pair);
                }
            }
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>Cache shared by all replicas through <see cref="IDistributedCache"/> (Azure Cache for Redis in production).</summary>
/// <remarks>
/// <see cref="IDistributedCache"/> has no set-if-absent, so two replicas handling the same message at the same instant can both
/// miss. Retries arrive after an ACK timeout, so in practice they do not.
/// </remarks>
internal sealed class DistributedDedupeCache : IMllpDedupeCache
{
    private const string Prefix = "mllp:dedupe:";

    private readonly IDistributedCache _cache;

    public DistributedDedupeCache(IDistributedCache cache) => _cache = cache;

    public async ValueTask<AckCode?> TryGetAsync(string key, CancellationToken cancellationToken)
    {
        var bytes = await _cache.GetAsync(Prefix + key, cancellationToken).ConfigureAwait(false);
        return bytes is { Length: 2 } && Enum.TryParse<AckCode>(System.Text.Encoding.ASCII.GetString(bytes), out var code) && Enum.IsDefined(code)
            ? code
            : null;
    }

    public async ValueTask SetAsync(string key, AckCode code, TimeSpan window, CancellationToken cancellationToken)
    {
        var options = new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = window };
        await _cache.SetAsync(Prefix + key, System.Text.Encoding.ASCII.GetBytes(code.ToString()), options, cancellationToken).ConfigureAwait(false);
    }
}
