using System.Text;
using MedIO.Mllp.Acks;
using MedIO.Mllp.Configuration;
using MedIO.Mllp.IntegrationTests.Support;
using MedIO.Mllp.Storage;
using MedIO.Mllp.Stores.ServiceBus;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MedIO.Mllp.IntegrationTests.Stores;

[TestFixture]
public class ServiceBusMessageStoreTests
{
    private static MllpServiceBusStoreOptions Options(Action<MllpServiceBusStoreOptions>? configure = null)
    {
        var options = new MllpServiceBusStoreOptions { FullyQualifiedNamespace = "unused.servicebus.windows.net" };
        configure?.Invoke(options);
        return options;
    }

    private static StoredMessage Message(string id, string? partitionKey = "PAT-SECRET-1", string text = "MSH|^~\\&|LABAPP|MAIN\rPID|1||PAT-SECRET-1\r") => new()
    {
        Partner = "P",
        Feed = "Results",
        SenderApplication = "LABAPP",
        SenderFacility = "MAIN",
        MessageType = "ORU^R01",
        ControlId = id,
        PartitionKey = partitionKey,
        Text = text,
        ReceivedAt = new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero),
    };

    private static ServiceBusMessageStore Store(FakeServiceBusQueue queue, Action<MllpServiceBusStoreOptions>? configure = null) =>
        new(queue, Options(configure));

    [Test]
    public async Task SaveAsync_SendsTheMessageWithDedupeKeySessionBodyAndTimeToLive()
    {
        var queue = new FakeServiceBusQueue();
        var message = Message("SB-1");

        var saved = await Store(queue).SaveAsync(message, CancellationToken.None);

        var sent = queue.Messages.Single();
        Assert.Multiple(() =>
        {
            Assert.That(saved, Is.True);
            Assert.That(sent.MessageId, Is.EqualTo(message.DedupeKey), "the broker dedupes on the message ID");
            Assert.That(sent.Subject, Is.EqualTo("ORU^R01"));
            Assert.That(Encoding.UTF8.GetString(sent.Body.Span), Is.EqualTo(message.Text));
            Assert.That(sent.TimeToLive, Is.EqualTo(TimeSpan.FromDays(7)));
            Assert.That(sent.Properties["controlId"], Is.EqualTo("SB-1"));
            Assert.That(sent.Properties["partner"], Is.EqualTo("P"));
            Assert.That(sent.Properties["senderApplication"], Is.EqualTo("LABAPP"));
            Assert.That(sent.Properties["receivedAt"], Is.EqualTo("2026-12-04T10:00:00.0000000Z"));
        });
    }

    [Test]
    public async Task SaveAsync_RetentionSetting_BecomesTheMessageTimeToLive()
    {
        var queue = new FakeServiceBusQueue();

        await Store(queue, o => o.Retention = TimeSpan.FromDays(3)).SaveAsync(Message("SB-2"), CancellationToken.None);

        Assert.That(queue.Messages.Single().TimeToLive, Is.EqualTo(TimeSpan.FromDays(3)));
    }

    [Test]
    public async Task SaveAsync_PatientIdentifiersNeverAppearInBrokerMetadata()
    {
        var queue = new FakeServiceBusQueue();

        await Store(queue).SaveAsync(Message("SB-3"), CancellationToken.None);

        var sent = queue.Messages.Single();
        var metadata = string.Join("|", sent.SessionId, sent.Subject, sent.MessageId, string.Join("|", sent.Properties.Values));
        Assert.That(metadata, Does.Not.Contain("PAT-SECRET-1"));
    }

    [Test]
    public void SessionFor_SameKey_AlwaysMapsToTheSameSession()
    {
        var first = ServiceBusMessageStore.SessionFor("PAT-" + 1);
        var second = ServiceBusMessageStore.SessionFor(string.Concat("PAT-", "1"));

        Assert.That(second, Is.EqualTo(first));
    }

    [Test]
    public void SessionFor_DifferentKeys_MapToDifferentSessions()
    {
        Assert.That(ServiceBusMessageStore.SessionFor("PAT-1"), Is.Not.EqualTo(ServiceBusMessageStore.SessionFor("PAT-2")));
    }

    [TestCase(null)]
    [TestCase("")]
    public void SessionFor_NoKey_UsesOneSharedSession(string? key)
    {
        Assert.That(ServiceBusMessageStore.SessionFor(key), Is.EqualTo("none"));
    }

    [Test]
    public void SessionFor_VeryLongKey_StaysWithinServiceBusLimit()
    {
        Assert.That(ServiceBusMessageStore.SessionFor(new string('k', 5000)), Has.Length.LessThanOrEqualTo(128));
    }

    [Test]
    public async Task SaveAsync_SamePatientMessages_ShareASessionSoTheirOrderIsKept()
    {
        var queue = new FakeServiceBusQueue();
        var store = Store(queue);

        await store.SaveAsync(Message("A-1", "PAT-1"), CancellationToken.None);
        await store.SaveAsync(Message("B-1", "PAT-2"), CancellationToken.None);
        await store.SaveAsync(Message("A-2", "PAT-1"), CancellationToken.None);

        var bySession = queue.Messages.GroupBy(m => m.SessionId).ToDictionary(g => g.Key, g => g.Select(m => (string)m.Properties["controlId"]).ToArray());
        Assert.That(bySession[ServiceBusMessageStore.SessionFor("PAT-1")], Is.EqualTo(new[] { "A-1", "A-2" }));
    }

    [Test]
    public async Task SaveAsync_Retry_IsDroppedByTheBrokerYetStillReportsSuccess()
    {
        var queue = new FakeServiceBusQueue();
        var store = Store(queue);

        var first = await store.SaveAsync(Message("SB-4"), CancellationToken.None);
        var retry = await store.SaveAsync(Message("SB-4"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.True);
            Assert.That(retry, Is.True, "the broker does not tell the sender it dropped a duplicate");
            Assert.That(queue.Messages, Has.Count.EqualTo(1));
            Assert.That(queue.DuplicatesDropped, Is.EqualTo(1));
        });
    }

    [Test]
    public void SaveAsync_BrokerUnreachable_Throws()
    {
        var queue = new FakeServiceBusQueue { Failure = new TimeoutException("servicebus timeout") };

        Assert.ThrowsAsync<TimeoutException>(async () => await Store(queue).SaveAsync(Message("SB-5"), CancellationToken.None).AsTask());
    }

    [Test]
    public async Task PurgeOnce_RemovesOnlyDeadLettersOlderThanRetention()
    {
        var queue = new FakeServiceBusQueue();
        var now = DateTimeOffset.UtcNow;
        queue.DeadLetter(Message("DL-OLD-1").ToOutgoing(), now.AddDays(-8));
        queue.DeadLetter(Message("DL-OLD-2").ToOutgoing(), now.AddDays(-40));
        queue.DeadLetter(Message("DL-NEW-1").ToOutgoing(), now.AddDays(-6));
        queue.DeadLetter(Message("DL-NEW-2").ToOutgoing(), now);
        using var metrics = new MetricsCollector();
        var service = new ServiceBusMaintenanceService(queue, Options(), NullLogger<ServiceBusMaintenanceService>.Instance);

        var purged = await service.PurgeOnceAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(purged, Is.EqualTo(2));
            Assert.That(queue.DeadLetters.Select(m => (string)m.Properties["controlId"]), Is.EquivalentTo(new[] { "DL-NEW-1", "DL-NEW-2" }));
            Assert.That(metrics.Get("mllp.store.purged", "mllp.kind=dead_letter", "mllp.store=servicebus"), Is.EqualTo(2));
        });
    }

    [Test]
    public async Task PurgeOnce_ShorterRetention_IsHonoured()
    {
        var queue = new FakeServiceBusQueue();
        queue.DeadLetter(Message("DL-1").ToOutgoing(), DateTimeOffset.UtcNow.AddHours(-2));
        queue.DeadLetter(Message("DL-2").ToOutgoing(), DateTimeOffset.UtcNow.AddMinutes(-10));
        var service = new ServiceBusMaintenanceService(queue, Options(o => o.Retention = TimeSpan.FromHours(1)), NullLogger<ServiceBusMaintenanceService>.Instance);

        await service.PurgeOnceAsync(CancellationToken.None);

        Assert.That(queue.DeadLetters.Single().Properties["controlId"], Is.EqualTo("DL-2"));
    }

    [Test]
    public async Task MaintenanceService_RunsOnItsIntervalAndSurvivesAFailedPurge()
    {
        var queue = new FakeServiceBusQueue { Failure = new TimeoutException("down") };
        queue.DeadLetter(Message("DL-BG").ToOutgoing(), DateTimeOffset.UtcNow.AddDays(-10));
        var logs = new LogSink();
        var service = new ServiceBusMaintenanceService(queue, Options(o => o.PurgeInterval = TimeSpan.FromMilliseconds(100)), new SinkLogger<ServiceBusMaintenanceService>(logs));
        await service.StartAsync(CancellationToken.None);
        await Task.Delay(350);

        queue.Failure = null;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (queue.DeadLetters.Count > 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
        }

        await service.StopAsync(CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(queue.DeadLetters, Is.Empty);
            Assert.That(queue.PurgeCalls, Is.GreaterThan(2));
            Assert.That(logs.Lines, Has.Some.Contains("Purging dead letters"));
        });
    }

    [Test]
    public async Task MaintenanceService_ProvisionQueueOn_ProvisionsBeforeRunning()
    {
        var queue = new FakeServiceBusQueue();
        var service = new ServiceBusMaintenanceService(queue, Options(o => o.ProvisionQueue = true), NullLogger<ServiceBusMaintenanceService>.Instance);

        await service.StartAsync(CancellationToken.None);
        await service.StopAsync(CancellationToken.None);

        Assert.That(queue.ProvisionCalls, Is.EqualTo(1));
    }

    [Test]
    public async Task MaintenanceService_ProvisionQueueOff_NeverTouchesQueueSettings()
    {
        var queue = new FakeServiceBusQueue();
        var service = new ServiceBusMaintenanceService(queue, Options(), NullLogger<ServiceBusMaintenanceService>.Instance);

        await service.StartAsync(CancellationToken.None);
        await service.StopAsync(CancellationToken.None);

        Assert.That(queue.ProvisionCalls, Is.Zero);
    }

    [Test]
    public void MaintenanceService_ProvisioningFails_StopsTheHostFromStarting()
    {
        var queue = new FakeServiceBusQueue { Failure = new UnauthorizedAccessException("no Manage rights") };
        var service = new ServiceBusMaintenanceService(queue, Options(o => o.ProvisionQueue = true), NullLogger<ServiceBusMaintenanceService>.Instance);

        Assert.ThrowsAsync<UnauthorizedAccessException>(async () => await service.StartAsync(CancellationToken.None));
    }

    [Test]
    public void Add_WithoutNamespaceOrConnectionString_Throws()
    {
        var builder = new ServiceCollection().AddMllp();

        Assert.Throws<ArgumentException>(() => builder.AddMllpServiceBusStore(_ => { }));
    }

    [Test]
    public async Task Server_ServiceBusFeed_ThreeReplicasWithASharedCache_QueueAndHandleARetriedMessageOnce()
    {
        var queue = new FakeServiceBusQueue();
        var shared = new MemoryDistributedCache(Microsoft.Extensions.Options.Options.Create(new MemoryDistributedCacheOptions()));
        void Extend(IServiceCollection services, IMllpBuilder builder)
        {
            services.AddSingleton<IDistributedCache>(shared);
            builder.AddMllpDistributedDedupeCache();
            builder.AddMllpServiceBusStore(Options(), queue);
        }

        await using var a = await ServerHarness.StartAsync(ServerHarness.PlainResults(f => f.Store = "ServiceBus"), extend: Extend);
        await using var b = await ServerHarness.StartAsync(ServerHarness.PlainResults(f => f.Store = "ServiceBus"), extend: Extend);
        await using var c = await ServerHarness.StartAsync(ServerHarness.PlainResults(f => f.Store = "ServiceBus"), extend: Extend);

        var codes = new List<AckCode?>();
        foreach (var server in new[] { a, b, c, a })
        {
            await using var client = await RawMllpClient.ConnectAsync(server.PortOf());
            await client.SendAsync(Hl7Samples.Message(controlId: "SB-E2E-1"));
            codes.Add((await client.ReadAckAsync())?.Code);
        }

        Assert.Multiple(() =>
        {
            Assert.That(codes, Has.All.EqualTo(AckCode.AA));
            Assert.That(queue.Messages, Has.Count.EqualTo(1), "stored once");
            Assert.That(a.Handler.Received.Count + b.Handler.Received.Count + c.Handler.Received.Count, Is.EqualTo(1), "handled once");
        });
    }

    [Test]
    public async Task Server_ServiceBusFeed_WithoutASharedCache_TheBrokerStillStoresOnceButHandlersMaySeeTheRetry()
    {
        var queue = new FakeServiceBusQueue();
        void Extend(IServiceCollection services, IMllpBuilder builder) => builder.AddMllpServiceBusStore(Options(), queue);
        await using var a = await ServerHarness.StartAsync(ServerHarness.PlainResults(f => f.Store = "ServiceBus"), extend: Extend);
        await using var b = await ServerHarness.StartAsync(ServerHarness.PlainResults(f => f.Store = "ServiceBus"), extend: Extend);

        foreach (var server in new[] { a, b })
        {
            await using var client = await RawMllpClient.ConnectAsync(server.PortOf());
            await client.SendAsync(Hl7Samples.Message(controlId: "SB-E2E-2"));
            await client.ReadAckAsync();
        }

        Assert.Multiple(() =>
        {
            Assert.That(queue.Messages, Has.Count.EqualTo(1));
            Assert.That(a.Handler.Received.Count + b.Handler.Received.Count, Is.EqualTo(2), "why scaled-out hosts also use the distributed dedupe cache");
        });
    }

    [Test]
    public async Task Server_ServiceBusUnreachable_AnswersArAndNeverCallsTheHandler()
    {
        var queue = new FakeServiceBusQueue { Failure = new TimeoutException("namespace unreachable") };
        await using var server = await ServerHarness.StartAsync(
            ServerHarness.PlainResults(f => f.Store = "ServiceBus"),
            extend: (_, builder) => builder.AddMllpServiceBusStore(Options(), queue));
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        await client.SendAsync(Hl7Samples.Message(controlId: "SB-E2E-3"));
        var ack = await client.ReadAckAsync();

        Assert.Multiple(() =>
        {
            Assert.That(ack?.Code, Is.EqualTo(AckCode.AR));
            Assert.That(server.Handler.Received, Is.Empty);
            Assert.That(queue.Messages, Is.Empty);
        });
    }

    [Test]
    public async Task Server_ServiceBusFeed_OnlyAcksAfterTheBrokerAcceptsTheMessage()
    {
        var queue = new FakeServiceBusQueue();
        var gate = new TaskCompletionSource();
        var slow = new SlowQueue(queue, gate.Task);
        await using var server = await ServerHarness.StartAsync(
            ServerHarness.PlainResults(f => f.Store = "ServiceBus"),
            extend: (_, builder) => builder.AddMllpServiceBusStore(Options(), slow));
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        await client.SendAsync(Hl7Samples.Message(controlId: "SB-E2E-4"));
        await Task.Delay(400);
        var handledEarly = server.Handler.Received.Count;
        var queuedEarly = queue.Messages.Count;
        gate.SetResult();
        var late = await client.ReadAckAsync(TimeSpan.FromSeconds(5));

        Assert.Multiple(() =>
        {
            Assert.That(handledEarly, Is.Zero, "the handler waits for the broker too");
            Assert.That(queuedEarly, Is.Zero);
            Assert.That(late?.Code, Is.EqualTo(AckCode.AA));
            Assert.That(queue.Messages, Has.Count.EqualTo(1));
        });
    }

    private sealed class SlowQueue(FakeServiceBusQueue inner, Task release) : IServiceBusTransport
    {
        public async ValueTask SendAsync(OutgoingServiceBusMessage message, CancellationToken cancellationToken)
        {
            await release;
            await inner.SendAsync(message, cancellationToken);
        }

        public Task<int> PurgeDeadLettersAsync(DateTimeOffset olderThan, CancellationToken cancellationToken) => inner.PurgeDeadLettersAsync(olderThan, cancellationToken);

        public Task ProvisionQueueAsync(CancellationToken cancellationToken) => inner.ProvisionQueueAsync(cancellationToken);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

internal static class StoredMessageExtensions
{
    public static OutgoingServiceBusMessage ToOutgoing(this StoredMessage message) => new(
        message.DedupeKey,
        ServiceBusMessageStore.SessionFor(message.PartitionKey),
        message.MessageType,
        Encoding.UTF8.GetBytes(message.Text),
        new Dictionary<string, object> { ["controlId"] = message.ControlId },
        TimeSpan.FromDays(7));
}
