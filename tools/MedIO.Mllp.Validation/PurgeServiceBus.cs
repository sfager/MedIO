using Azure.Identity;
using Azure.Messaging.ServiceBus;

namespace MedIO.Mllp.Validation;

/// <summary>Deletes every message from a session-enabled queue and its dead-letter queue by receiving and completing them.</summary>
internal static class PurgeServiceBus
{
    public static async Task<int> RunAsync(string fullyQualifiedNamespace, string queue)
    {
        await using var client = new ServiceBusClient(fullyQualifiedNamespace, new AzureCliCredential());
        var removed = 0;

        // Active messages: sessions must be accepted one at a time.
        while (true)
        {
            ServiceBusSessionReceiver receiver;
            try
            {
                receiver = await client.AcceptNextSessionAsync(queue, new ServiceBusSessionReceiverOptions { ReceiveMode = ServiceBusReceiveMode.ReceiveAndDelete }, CancellationToken.None);
            }
            catch (ServiceBusException ex) when (ex.Reason == ServiceBusFailureReason.ServiceTimeout)
            {
                break; // no more sessions with messages
            }

            await using (receiver)
            {
                while (true)
                {
                    var batch = await receiver.ReceiveMessagesAsync(500, TimeSpan.FromSeconds(2));
                    if (batch.Count == 0)
                    {
                        break;
                    }

                    removed += batch.Count;
                }
            }

            Console.WriteLine($"removed so far: {removed}");
        }

        var dead = client.CreateReceiver(queue, new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter, ReceiveMode = ServiceBusReceiveMode.ReceiveAndDelete });
        var deadRemoved = 0;
        while (true)
        {
            var batch = await dead.ReceiveMessagesAsync(500, TimeSpan.FromSeconds(2));
            if (batch.Count == 0)
            {
                break;
            }

            deadRemoved += batch.Count;
        }

        await dead.DisposeAsync();
        Console.WriteLine($"purged {removed} active and {deadRemoved} dead-lettered messages from {queue}");
        return 0;
    }
}
