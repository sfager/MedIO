using System.Collections.Concurrent;
using MedIO.Mllp.Storage;

namespace MedIO.Mllp.IntegrationTests.Support;

/// <summary>An in-memory <see cref="IMllpMessageStore"/> that dedupes on <see cref="StoredMessage.DedupeKey"/>, like a real provider.</summary>
internal sealed class FakeStore : IMllpMessageStore
{
    private readonly ConcurrentDictionary<string, StoredMessage> _stored = new();

    /// <summary>Messages durably saved, in save order.</summary>
    public ConcurrentQueue<StoredMessage> Saved { get; } = new();

    /// <summary>Every call, including duplicates and failures.</summary>
    public int Calls => Volatile.Read(ref _calls);

    private int _calls;

    /// <summary>While set, every save throws it, like an unreachable database.</summary>
    public Exception? Failure { get; set; }

    /// <summary>Runs inside each save, before it is durable.</summary>
    public Func<Task>? Delay { get; set; }

    public async ValueTask<bool> SaveAsync(StoredMessage message, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        if (Delay is { } delay)
        {
            await delay();
        }

        if (Failure is { } failure)
        {
            throw failure;
        }

        if (!_stored.TryAdd(message.DedupeKey, message))
        {
            return false;
        }

        Saved.Enqueue(message);
        return true;
    }
}

/// <summary>An <see cref="MedIO.Mllp.Storage.IMllpDedupeCache"/> that always fails, like an unreachable Redis.</summary>
internal sealed class BrokenDedupeCache : IMllpDedupeCache
{
    public ValueTask<MedIO.Mllp.Acks.AckCode?> TryGetAsync(string key, CancellationToken cancellationToken) => throw new InvalidOperationException("cache down");

    public ValueTask SetAsync(string key, MedIO.Mllp.Acks.AckCode code, TimeSpan window, CancellationToken cancellationToken) => throw new InvalidOperationException("cache down");
}
