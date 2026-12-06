using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MedIO.Mllp.Storage;
using Azure.Core;

namespace MedIO.Mllp.Stores.ServiceBus;

/// <summary>Settings for the Service Bus store. Connection secrets come from Key Vault or user secrets; managed identity needs none.</summary>
public sealed class MllpServiceBusStoreOptions
{
    /// <summary>The namespace host, for example <c>my-bus.servicebus.windows.net</c>, used with managed identity. Set this or <see cref="ConnectionString"/>.</summary>
    public string? FullyQualifiedNamespace { get; set; }

    /// <summary>A connection string, for local development. Prefer <see cref="FullyQualifiedNamespace"/> with managed identity.</summary>
    public string? ConnectionString { get; set; }

    /// <summary>The client ID of a user-assigned managed identity. Unset uses the system-assigned identity or the developer's sign-in.</summary>
    public string? ManagedIdentityClientId { get; set; }

    /// <summary>Replaces the default credential when <see cref="FullyQualifiedNamespace"/> is used.</summary>
    public TokenCredential? Credential { get; set; }

    /// <summary>The queue messages are sent to. It must require sessions and duplicate detection. Default <c>mllp-messages</c>.</summary>
    public string QueueName { get; set; } = "mllp-messages";

    /// <summary>Message time-to-live, and how old a dead letter must be to be purged. Default 7 days.</summary>
    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(7);

    /// <summary>The queue's duplicate-detection window when the store provisions it. Default 10 minutes, matching <c>DedupeWindow</c>.</summary>
    public TimeSpan DuplicateDetectionWindow { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>How often dead letters older than <see cref="Retention"/> are purged. Default 1 hour.</summary>
    public TimeSpan PurgeInterval { get; set; } = TimeSpan.FromHours(1);

    /// <summary>
    /// Creates the queue, or updates its time-to-live and duplicate-detection window, at startup. Needs Manage rights, so it is off by
    /// default: create the queue with your infrastructure code (requires sessions, duplicate detection, time-to-live = <see cref="Retention"/>).
    /// </summary>
    public bool ProvisionQueue { get; set; }
}

/// <summary>One message to put on the queue.</summary>
internal sealed record OutgoingServiceBusMessage(
    string MessageId,
    string SessionId,
    string Subject,
    ReadOnlyMemory<byte> Body,
    IReadOnlyDictionary<string, object> Properties,
    TimeSpan TimeToLive);

/// <summary>The few Service Bus operations the store needs, so the store logic can be tested without a namespace.</summary>
internal interface IServiceBusTransport : IAsyncDisposable
{
    /// <summary>Sends the message and returns once the broker has accepted it. The broker drops a repeated <see cref="OutgoingServiceBusMessage.MessageId"/> inside its duplicate-detection window.</summary>
    ValueTask SendAsync(OutgoingServiceBusMessage message, CancellationToken cancellationToken);

    /// <summary>Removes dead letters enqueued before <paramref name="olderThan"/>. Returns how many.</summary>
    Task<int> PurgeDeadLettersAsync(DateTimeOffset olderThan, CancellationToken cancellationToken);

    /// <summary>Creates the queue or updates its time-to-live and duplicate-detection window.</summary>
    Task ProvisionQueueAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Sends each message to a session-enabled queue before it is acknowledged. The message ID is the dedupe key, so the broker's
/// duplicate detection drops retries inside its window. The broker does not say when it dropped one, so <see cref="SaveAsync"/> returns
/// <see langword="true"/> for retries; the server's dedupe cache keeps the handler from seeing them twice.
/// </summary>
internal sealed class ServiceBusMessageStore : IMllpMessageStore
{
    private const int MaxSessionKeyHash = 64;

    private readonly IServiceBusTransport _transport;
    private readonly MllpServiceBusStoreOptions _options;

    public ServiceBusMessageStore(IServiceBusTransport transport, MllpServiceBusStoreOptions options)
    {
        _transport = transport;
        _options = options;
    }

    public async ValueTask<bool> SaveAsync(StoredMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var outgoing = new OutgoingServiceBusMessage(
            MessageId: message.DedupeKey,
            SessionId: SessionFor(message.PartitionKey),
            Subject: message.MessageType,
            Body: Encoding.UTF8.GetBytes(message.Text),
            Properties: new Dictionary<string, object>
            {
                ["partner"] = message.Partner,
                ["feed"] = message.Feed,
                ["controlId"] = message.ControlId,
                ["senderApplication"] = message.SenderApplication,
                ["senderFacility"] = message.SenderFacility,
                ["receivedAt"] = message.ReceivedAt.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
            },
            TimeToLive: _options.Retention);
        await _transport.SendAsync(outgoing, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// The session for a partition key: a hash, so the patient or visit number is not sitting in broker metadata, while the same key
    /// always maps to the same session and keeps its messages in order. Messages without a key share one session.
    /// </summary>
    internal static string SessionFor(string? partitionKey)
    {
        if (string.IsNullOrEmpty(partitionKey))
        {
            return "none";
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(partitionKey)))[..MaxSessionKeyHash].ToLowerInvariant();
    }
}
