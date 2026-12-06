using Microsoft.Extensions.DependencyInjection;
using MedIO.Mllp.Configuration;
using MedIO.Mllp.Diagnostics;
using MedIO.Mllp.IntegrationTests.Support;
using MedIO.Mllp.Server;

namespace MedIO.Mllp.IntegrationTests.Server;

/// <summary>The server-side ACK latency histogram that the ACK p95 SLO alerts read.</summary>
[TestFixture]
public class MllpServerAckLatencyMetricTests
{
    [Test]
    public async Task StorelessFeed_RecordsOneLatencyTaggedNone()
    {
        using var metrics = new MetricsCollector();
        await using var server = await ServerHarness.StartAsync(ServerHarness.PlainResults());
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        await client.SendAsync(Hl7Samples.Message(controlId: "L-1"));
        await client.ReadAckAsync();

        Assert.That(metrics.Get("mllp.server.ack.duration|count", "mllp.partner=P", "mllp.feed=Results", $"{MllpTelemetry.StoreTag}=none"), Is.EqualTo(1));
    }

    [Test]
    public async Task StoreBackedFeed_RecordsOneLatencyTaggedStored()
    {
        using var metrics = new MetricsCollector();
        await using var server = await ServerHarness.StartAsync(
            ServerHarness.PlainResults(f => f.Store = "Fake"),
            extend: (services, builder) =>
            {
                services.AddSingleton(new FakeStore());
                builder.AddMllpMessageStore<FakeStore>("Fake");
            });
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        await client.SendAsync(Hl7Samples.Message(controlId: "L-2"));
        await client.ReadAckAsync();

        Assert.That(metrics.Get("mllp.server.ack.duration|count", "mllp.partner=P", "mllp.feed=Results", $"{MllpTelemetry.StoreTag}=stored"), Is.EqualTo(1));
    }

    [Test]
    public async Task DeferredApplicationAck_IsNotCountedAsServerLatency()
    {
        using var metrics = new MetricsCollector();
        var handler = new RecordingHandler((m, token) =>
        {
            _ = Task.Run(async () => await m.DeferredAck!.SendAsync(MllpHandlerResult.Accept(), CancellationToken.None), token);
            return Task.FromResult(MllpHandlerResult.Defer());
        });
        await using var server = await ServerHarness.StartAsync(ServerHarness.PlainResults(f => f.AckMode = MllpAckMode.Enhanced), handler);
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        await client.SendAsync(Hl7Samples.Message(controlId: "L-3", accept: "AL", application: "AL"));
        await client.ReadAckAsync();
        await client.ReadAckAsync();

        Assert.That(metrics.Get("mllp.server.ack.duration|count", "mllp.partner=P", "mllp.feed=Results", $"{MllpTelemetry.StoreTag}=none"), Is.EqualTo(1));
    }

    [Test]
    public async Task EachFirstAck_IsCountedOnceAsMetOrMissed()
    {
        using var metrics = new MetricsCollector();
        await using var server = await ServerHarness.StartAsync(ServerHarness.PlainResults());
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        await client.SendAsync(Hl7Samples.Message(controlId: "L-4"));
        await client.ReadAckAsync();

        long Slo(string outcome) => metrics.Get("mllp.server.ack.slo", "mllp.partner=P", "mllp.feed=Results", $"{MllpTelemetry.StoreTag}=none", $"{MllpTelemetry.SloTag}={outcome}");
        Assert.That(Slo("met") + Slo("missed"), Is.EqualTo(1));
    }
}
