using Azure.Identity;
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;

namespace MedIO.Mllp.Stores.ServiceBus;

/// <summary>The real Azure Service Bus transport.</summary>
internal sealed class AzureServiceBusTransport : IServiceBusTransport
{
    private const int PurgeBatch = 100;
    private static readonly TimeSpan s_receiveWait = TimeSpan.FromSeconds(2);

    private readonly MllpServiceBusStoreOptions _options;
    private readonly ServiceBusClient _client;
    private readonly ServiceBusSender _sender;

    public AzureServiceBusTransport(MllpServiceBusStoreOptions options)
    {
        _options = options;
        _client = CreateClient(options);
        _sender = _client.CreateSender(options.QueueName);
    }

    public async ValueTask SendAsync(OutgoingServiceBusMessage message, CancellationToken cancellationToken)
    {
        var outgoing = new ServiceBusMessage(message.Body)
        {
            MessageId = message.MessageId,
            SessionId = message.SessionId,
            Subject = message.Subject,
            ContentType = "x-application/hl7-v2+er7; charset=utf-8",
            TimeToLive = message.TimeToLive,
        };
        foreach (var (key, value) in message.Properties)
        {
            outgoing.ApplicationProperties[key] = value;
        }

        await _sender.SendMessageAsync(outgoing, cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> PurgeDeadLettersAsync(DateTimeOffset olderThan, CancellationToken cancellationToken)
    {
        await using var receiver = _client.CreateReceiver(_options.QueueName, new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter, ReceiveMode = ServiceBusReceiveMode.PeekLock });
        var purged = 0;
        while (true)
        {
            var batch = await receiver.ReceiveMessagesAsync(PurgeBatch, s_receiveWait, cancellationToken).ConfigureAwait(false);
            if (batch.Count == 0)
            {
                return purged;
            }

            var keptAny = false;
            foreach (var message in batch)
            {
                if (message.EnqueuedTime < olderThan)
                {
                    await receiver.CompleteMessageAsync(message, cancellationToken).ConfigureAwait(false);
                    purged++;
                }
                else
                {
                    keptAny = true;
                    await receiver.AbandonMessageAsync(message, cancellationToken: cancellationToken).ConfigureAwait(false);
                }
            }

            if (keptAny)
            {
                return purged; // dead letters arrive oldest first, so the rest are newer too
            }
        }
    }

    public async Task ProvisionQueueAsync(CancellationToken cancellationToken)
    {
        var admin = _options.ConnectionString is { Length: > 0 } connection
            ? new ServiceBusAdministrationClient(connection)
            : new ServiceBusAdministrationClient(_options.FullyQualifiedNamespace, Credential(_options));
        if (await admin.QueueExistsAsync(_options.QueueName, cancellationToken).ConfigureAwait(false))
        {
            QueueProperties existing = await admin.GetQueueAsync(_options.QueueName, cancellationToken).ConfigureAwait(false);
            existing.DefaultMessageTimeToLive = _options.Retention;
            existing.DuplicateDetectionHistoryTimeWindow = _options.DuplicateDetectionWindow;
            await admin.UpdateQueueAsync(existing, cancellationToken).ConfigureAwait(false);
            return;
        }

        await admin.CreateQueueAsync(
            new CreateQueueOptions(_options.QueueName)
            {
                RequiresSession = true,
                RequiresDuplicateDetection = true,
                DuplicateDetectionHistoryTimeWindow = _options.DuplicateDetectionWindow,
                DefaultMessageTimeToLive = _options.Retention,
                DeadLetteringOnMessageExpiration = false,
            },
            cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await _sender.DisposeAsync().ConfigureAwait(false);
        await _client.DisposeAsync().ConfigureAwait(false);
    }

    private static ServiceBusClient CreateClient(MllpServiceBusStoreOptions options) =>
        options.ConnectionString is { Length: > 0 } connection
            ? new ServiceBusClient(connection)
            : new ServiceBusClient(options.FullyQualifiedNamespace, Credential(options));

    private static Azure.Core.TokenCredential Credential(MllpServiceBusStoreOptions options) =>
        options.Credential ?? new DefaultAzureCredential(new DefaultAzureCredentialOptions { ManagedIdentityClientId = options.ManagedIdentityClientId });
}
