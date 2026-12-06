using MedIO.Mllp.Stores.ServiceBus;

namespace MedIO.Mllp.IntegrationTests.Support;

/// <summary>
/// An in-memory queue that follows the Service Bus behaviour the store relies on: a repeated message ID inside the duplicate-detection
/// window is silently dropped, messages carry a session ID and time-to-live, and dead letters sit in their own sub-queue until purged.
/// </summary>
internal sealed class FakeServiceBusQueue : IServiceBusTransport
{
    private readonly object _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _seen = new(StringComparer.Ordinal);
    private readonly List<(OutgoingServiceBusMessage Message, DateTimeOffset EnqueuedAt)> _messages = [];
    private readonly List<(OutgoingServiceBusMessage Message, DateTimeOffset EnqueuedAt)> _deadLetters = [];

    public Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.UtcNow;

    public TimeSpan DuplicateDetectionWindow { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>While set, sends and purges throw it, like an unreachable namespace.</summary>
    public Exception? Failure { get; set; }

    public int DuplicatesDropped { get; private set; }

    public int ProvisionCalls { get; private set; }

    public int PurgeCalls { get; private set; }

    public IReadOnlyList<OutgoingServiceBusMessage> Messages
    {
        get
        {
            lock (_gate)
            {
                return [.. _messages.Select(m => m.Message)];
            }
        }
    }

    public IReadOnlyList<OutgoingServiceBusMessage> DeadLetters
    {
        get
        {
            lock (_gate)
            {
                return [.. _deadLetters.Select(m => m.Message)];
            }
        }
    }

    /// <summary>Puts a message straight into the dead-letter sub-queue, as if a consumer gave up on it at <paramref name="enqueuedAt"/>.</summary>
    public void DeadLetter(OutgoingServiceBusMessage message, DateTimeOffset enqueuedAt)
    {
        lock (_gate)
        {
            _deadLetters.Add((message, enqueuedAt));
        }
    }

    public ValueTask SendAsync(OutgoingServiceBusMessage message, CancellationToken cancellationToken)
    {
        if (Failure is { } failure)
        {
            throw failure;
        }

        lock (_gate)
        {
            var now = Clock();
            if (_seen.TryGetValue(message.MessageId, out var firstSeen) && now - firstSeen < DuplicateDetectionWindow)
            {
                DuplicatesDropped++;
                return ValueTask.CompletedTask; // accepted without error, but not enqueued: that is how the broker behaves
            }

            _seen[message.MessageId] = now;
            _messages.Add((message, now));
        }

        return ValueTask.CompletedTask;
    }

    public Task<int> PurgeDeadLettersAsync(DateTimeOffset olderThan, CancellationToken cancellationToken)
    {
        PurgeCalls++;
        if (Failure is { } failure)
        {
            throw failure;
        }

        lock (_gate)
        {
            return Task.FromResult(_deadLetters.RemoveAll(m => m.EnqueuedAt < olderThan));
        }
    }

    public Task ProvisionQueueAsync(CancellationToken cancellationToken)
    {
        ProvisionCalls++;
        return Failure is { } failure ? throw failure : Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
