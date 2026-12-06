using MedIO.Mllp.Acks;
using MedIO.Mllp.Configuration;
using MedIO.Mllp.IntegrationTests.Support;
using MedIO.Mllp.Server;
using MedIO.Mllp.Storage;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace MedIO.Mllp.IntegrationTests.Server;

[TestFixture]
public class MllpServerDurabilityTests
{
    private static Task<ServerHarness> Start(
        RecordingHandler? handler = null,
        FakeStore? store = null,
        Action<IServiceCollection, IMllpBuilder>? extend = null,
        Action<MllpOptions>? root = null)
    {
        Action<IServiceCollection, IMllpBuilder> wire = (services, builder) =>
        {
            if (store is not null)
            {
                services.AddSingleton(store);
                builder.AddMllpMessageStore<FakeStore>("Fake");
            }

            extend?.Invoke(services, builder);
        };
        return ServerHarness.StartAsync(
            ServerHarness.PlainResults(store is null ? null : f => f.Store = "Fake", root),
            handler,
            extend: wire);
    }

    /// <summary>Sends one message on a fresh connection and returns the ACK code.</summary>
    private static async Task<AckCode?> Send(ServerHarness server, string controlId, string app = "LABAPP", string facility = "MAIN")
    {
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());
        await client.SendAsync(Hl7Samples.Message(controlId: controlId, app: app, facility: facility));
        return (await client.ReadAckAsync())?.Code;
    }

    [Test]
    public async Task Retry_StoreNone_IsHandledOnceAndAnsweredWithTheOriginalCode()
    {
        await using var server = await Start();
        using var metrics = new MetricsCollector();

        var first = await Send(server, "D-1");
        var retry = await Send(server, "D-1");

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.EqualTo(AckCode.AA));
            Assert.That(retry, Is.EqualTo(AckCode.AA));
            Assert.That(server.Handler.Received, Has.Count.EqualTo(1));
            Assert.That(metrics.Get("mllp.dedupe.hits", "mllp.feed=Results", "mllp.partner=P", "mllp.source=cache"), Is.EqualTo(1));
        });
    }

    [Test]
    public async Task Retry_FirstAnsweredAe_GetsAeAgainWithoutHandlingAgain()
    {
        var handler = new RecordingHandler((_, _) => Task.FromResult(MllpHandlerResult.Error("bad data")));
        await using var server = await Start(handler);

        var first = await Send(server, "D-2");
        var retry = await Send(server, "D-2");

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.EqualTo(AckCode.AE));
            Assert.That(retry, Is.EqualTo(AckCode.AE));
            Assert.That(server.Handler.Received, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task Retry_FirstAnsweredAr_IsHandledAgainBecauseArAsksForARetry()
    {
        var calls = 0;
        var handler = new RecordingHandler((_, _) => Task.FromResult(Interlocked.Increment(ref calls) == 1 ? MllpHandlerResult.Reject("busy") : MllpHandlerResult.Accept()));
        await using var server = await Start(handler);

        var first = await Send(server, "D-3");
        var retry = await Send(server, "D-3");

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.EqualTo(AckCode.AR));
            Assert.That(retry, Is.EqualTo(AckCode.AA));
            Assert.That(server.Handler.Received, Has.Count.EqualTo(2));
        });
    }

    [Test]
    public async Task SameControlIdFromAnotherSender_IsNotADuplicate()
    {
        await using var server = await Start();

        await Send(server, "D-4", app: "LABAPP");
        await Send(server, "D-4", app: "OTHERAPP");
        await Send(server, "D-4", app: "LABAPP", facility: "OTHER");

        Assert.That(server.Handler.Received, Has.Count.EqualTo(3));
    }

    [Test]
    public async Task DedupeWindowElapsed_TheSameMessageIsHandledAgain()
    {
        await using var server = await Start(root: o => o.DedupeWindow = TimeSpan.FromMilliseconds(250));

        await Send(server, "D-5");
        await Task.Delay(500);
        await Send(server, "D-5");

        Assert.That(server.Handler.Received, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task DedupeCacheDown_MessagesAreStillHandledAndTheFailureIsLogged()
    {
        await using var server = await Start(extend: (services, _) =>
        {
            services.AddSingleton<IMllpDedupeCache>(new BrokenDedupeCache());
        });

        var first = await Send(server, "D-6");
        var second = await Send(server, "D-6");

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.EqualTo(AckCode.AA));
            Assert.That(second, Is.EqualTo(AckCode.AA));
            Assert.That(server.Handler.Received, Has.Count.EqualTo(2), "fail open: better a duplicate than a lost message");
            Assert.That(server.Logs.Lines, Has.Some.Contains("dedupe cache failed"));
        });
    }

    [Test]
    public async Task StoreFeed_SavesBeforeTheHandlerRunsAndBeforeTheAck()
    {
        var store = new FakeStore();
        var order = new List<string>();
        var handler = new RecordingHandler((_, _) =>
        {
            lock (order)
            {
                order.Add($"handler(saved={store.Saved.Count})");
            }

            return Task.FromResult(MllpHandlerResult.Accept());
        });
        store.Delay = async () =>
        {
            await Task.Delay(150);
            lock (order)
            {
                order.Add("store-saving");
            }
        };
        await using var server = await Start(handler, store);

        var code = await Send(server, "S-1");

        Assert.Multiple(() =>
        {
            Assert.That(code, Is.EqualTo(AckCode.AA));
            Assert.That(order, Is.EqualTo(new[] { "store-saving", "handler(saved=1)" }));
            Assert.That(store.Saved.Single().ControlId, Is.EqualTo("S-1"));
        });
    }

    [Test]
    public async Task StoreFeed_StoredMessageCarriesSenderPartitionKeyAndTheBody()
    {
        var store = new FakeStore();
        await using var server = await Start(store: store);

        await Send(server, "S-2");

        var saved = store.Saved.Single();
        Assert.Multiple(() =>
        {
            Assert.That(saved.Partner, Is.EqualTo("P"));
            Assert.That(saved.Feed, Is.EqualTo("Results"));
            Assert.That(saved.SenderApplication, Is.EqualTo("LABAPP"));
            Assert.That(saved.SenderFacility, Is.EqualTo("MAIN"));
            Assert.That(saved.MessageType, Does.StartWith("ORU^R01"));
            Assert.That(saved.PartitionKey, Is.Not.Null, "Results feeds partition by PID-3");
            Assert.That(saved.Text, Does.StartWith("MSH|"));
        });
    }

    [Test]
    public async Task StoreFeed_StoreSaysDuplicate_AnswersAaWithoutHandlingAgain()
    {
        var store = new FakeStore();
        // Two servers sharing a store but not a cache: the store is what catches the retry.
        await using var a = await Start(store: store);
        await using var b = await Start(store: store);
        using var metrics = new MetricsCollector();

        var first = await Send(a, "S-3");
        var retry = await Send(b, "S-3");

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.EqualTo(AckCode.AA));
            Assert.That(retry, Is.EqualTo(AckCode.AA));
            Assert.That(store.Saved, Has.Count.EqualTo(1));
            Assert.That(a.Handler.Received.Count + b.Handler.Received.Count, Is.EqualTo(1));
            Assert.That(metrics.Get("mllp.dedupe.hits", "mllp.feed=Results", "mllp.partner=P", "mllp.source=store"), Is.EqualTo(1));
        });
    }

    [Test]
    public async Task StoreFeed_StoreFails_AnswersArSoTheSenderRetriesAndNeverCallsTheHandler()
    {
        var store = new FakeStore { Failure = new TimeoutException("sql timeout, server=secret-db") };
        await using var server = await Start(store: store);
        using var metrics = new MetricsCollector();

        var code = await Send(server, "S-4");

        Assert.Multiple(() =>
        {
            Assert.That(code, Is.EqualTo(AckCode.AR));
            Assert.That(server.Handler.Received, Is.Empty);
            Assert.That(metrics.Get("mllp.store.duration|count", "mllp.feed=Results", "mllp.partner=P", "mllp.result=failed"), Is.EqualTo(1));
            Assert.That(server.Logs.Lines, Has.Some.Contains("saving to the store failed"));
        });
    }

    [Test]
    public async Task StoreFeed_AfterAStoreFailure_TheRetryIsStoredAndHandledOnce()
    {
        var store = new FakeStore { Failure = new TimeoutException("down") };
        await using var server = await Start(store: store);
        await using var clients = ClientHarness.Create(ClientHarness.PlainTo(server.PortOf(), f => f.MaxRetries = 20));
        var send = clients.Client().SendAsync(Hl7Samples.Message(controlId: "S-5"), CancellationToken.None).AsTask();
        await Task.Delay(300);

        store.Failure = null;
        var result = await send;

        Assert.Multiple(() =>
        {
            Assert.That(result.Code, Is.EqualTo(AckCode.AA));
            Assert.That(result.Attempts, Is.GreaterThan(1));
            Assert.That(store.Saved, Has.Count.EqualTo(1));
            Assert.That(server.Handler.Received, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task StoreFeed_StoreMetrics_RecordSavedAndDuplicate()
    {
        var store = new FakeStore();
        await using var server = await Start(store: store, extend: (s, _) => s.AddSingleton<IMllpDedupeCache>(new BrokenDedupeCache()));
        using var metrics = new MetricsCollector();

        await Send(server, "S-6");
        await Send(server, "S-6");

        Assert.Multiple(() =>
        {
            Assert.That(metrics.Get("mllp.store.duration|count", "mllp.feed=Results", "mllp.partner=P", "mllp.result=saved"), Is.EqualTo(1));
            Assert.That(metrics.Get("mllp.store.duration|count", "mllp.feed=Results", "mllp.partner=P", "mllp.result=duplicate"), Is.EqualTo(1));
        });
    }

    [Test]
    public void Start_FeedNamesAnUnregisteredStore_FailsAndNamesIt()
    {
        var ex = Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await ServerHarness.StartAsync(ServerHarness.PlainResults(f => f.Store = "Nope")));

        Assert.That(ex!.Message, Does.Contain("Nope"));
    }

    [Test]
    public async Task ThreeReplicas_RetryOnAnotherReplica_IsHandledOnceAcrossAllOfThem()
    {
        var shared = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        void UseSharedCache(IServiceCollection services, IMllpBuilder builder)
        {
            services.AddSingleton<IDistributedCache>(shared);
            builder.AddMllpDistributedDedupeCache();
        }

        await using var a = await Start(extend: UseSharedCache);
        await using var b = await Start(extend: UseSharedCache);
        await using var c = await Start(extend: UseSharedCache);

        var codes = new[] { await Send(a, "R-1"), await Send(b, "R-1"), await Send(c, "R-1"), await Send(a, "R-1") };

        Assert.Multiple(() =>
        {
            Assert.That(codes, Has.All.EqualTo(AckCode.AA));
            Assert.That(a.Handler.Received.Count + b.Handler.Received.Count + c.Handler.Received.Count, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task ThreeReplicas_WithoutTheSharedCache_RetriesOnAnotherReplicaAreHandledAgain()
    {
        await using var a = await Start();
        await using var b = await Start();
        await using var c = await Start();

        await Send(a, "R-2");
        await Send(b, "R-2");
        await Send(c, "R-2");

        Assert.That(a.Handler.Received.Count + b.Handler.Received.Count + c.Handler.Received.Count, Is.EqualTo(3), "why the distributed cache is recommended for scale-out");
    }

    [Test]
    public async Task ThreeReplicas_StoreFeedsWithASharedStore_StoreAndHandleARetriedMessageOnce()
    {
        var store = new FakeStore();
        var shared = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        void UseSharedCache(IServiceCollection services, IMllpBuilder builder)
        {
            services.AddSingleton<IDistributedCache>(shared);
            builder.AddMllpDistributedDedupeCache();
        }

        await using var a = await Start(store: store, extend: UseSharedCache);
        await using var b = await Start(store: store, extend: UseSharedCache);
        await using var c = await Start(store: store, extend: UseSharedCache);

        await Send(a, "R-3");
        await Send(c, "R-3");
        await Send(b, "R-3");

        Assert.Multiple(() =>
        {
            Assert.That(store.Saved, Has.Count.EqualTo(1));
            Assert.That(a.Handler.Received.Count + b.Handler.Received.Count + c.Handler.Received.Count, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task DuplicateAndStoreLogs_NeverContainMessageContent()
    {
        var store = new FakeStore { Failure = new TimeoutException("db down") };
        await using var server = await Start(store: store);

        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());
        await client.SendAsync(Hl7Samples.Message(controlId: "L-1", patientId: "PHI-STORE-1"));
        await client.ReadAckAsync();
        store.Failure = null;
        await client.SendAsync(Hl7Samples.Message(controlId: "L-1", patientId: "PHI-STORE-1"));
        await client.ReadAckAsync();
        await client.SendAsync(Hl7Samples.Message(controlId: "L-1", patientId: "PHI-STORE-1"));
        await client.ReadAckAsync();

        var all = string.Join("\n", server.Logs.Lines);
        Assert.Multiple(() =>
        {
            Assert.That(all, Does.Not.Contain("PHI-STORE-1"));
            Assert.That(all, Does.Not.Contain("TESTPATIENT"));
            Assert.That(all, Does.Contain("duplicate answered"));
        });
    }
}
