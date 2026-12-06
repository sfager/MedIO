using System.Diagnostics;
using System.Diagnostics.Metrics;
using MedIO.Mllp.Acks;
using MedIO.Mllp.Diagnostics;
using MedIO.Mllp.IntegrationTests.Support;
using MedIO.Mllp.Server;
using static MedIO.Mllp.IntegrationTests.Support.Wire;

namespace MedIO.Mllp.IntegrationTests.Server;

[TestFixture]
public class MllpServerLifecycleTests
{
    [Test]
    public async Task Stop_IdleConnection_IsClosedImmediately()
    {
        await using var server = await ServerHarness.StartAsync(ServerHarness.PlainResults());
        await using var idle = await RawMllpClient.ConnectAsync(server.PortOf());
        await Task.Delay(100);

        var stopwatch = Stopwatch.StartNew();
        await server.StopAsync();

        Assert.Multiple(async () =>
        {
            Assert.That(stopwatch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(3)));
            Assert.That(await idle.WaitForCloseAsync(), Is.True);
        });
    }

    [Test]
    public async Task Stop_HandlerStillRunning_FinishesAndAcksBeforeClosing()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new RecordingHandler(async (_, _) =>
        {
            entered.SetResult();
            await release.Task;
            return MllpHandlerResult.Accept();
        });
        await using var server = await ServerHarness.StartAsync(ServerHarness.PlainResults(), handler);
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());
        await client.SendAsync(Hl7Samples.Message(controlId: "DRAIN-1"));
        await entered.Task;

        var stopping = server.StopAsync();
        await Task.Delay(300);
        Assert.That(stopping.IsCompleted, Is.False, "stop should wait for the running handler");
        release.SetResult();
        var ack = await client.ReadAckAsync();
        await stopping;

        Assert.Multiple(async () =>
        {
            Assert.That(ack?.Code, Is.EqualTo(AckCode.AA));
            Assert.That(ack?.ControlId, Is.EqualTo("DRAIN-1"));
            Assert.That(await client.WaitForCloseAsync(), Is.True);
        });
    }

    [Test]
    public async Task Stop_HandlerOutlastsGracePeriod_ConnectionIsClosedAndHandlerCancelled()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new RecordingHandler(async (_, ct) =>
        {
            entered.SetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException)
            {
                cancelled.SetResult();
                throw;
            }

            return MllpHandlerResult.Accept();
        });
        var configure = ServerHarness.PlainResults(f => f.HandlerTimeout = TimeSpan.FromMinutes(5), o => o.ShutdownGracePeriod = TimeSpan.FromMilliseconds(300));
        await using var server = await ServerHarness.StartAsync(configure, handler);
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());
        await client.SendAsync(Hl7Samples.Message());
        await entered.Task;

        var stopwatch = Stopwatch.StartNew();
        await server.StopAsync();

        Assert.Multiple(async () =>
        {
            Assert.That(stopwatch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(5)));
            Assert.That(cancelled.Task.Wait(TimeSpan.FromSeconds(5)), Is.True);
            Assert.That(await client.ReadAckAsync(TimeSpan.FromSeconds(3)), Is.Null);
        });
    }

    [Test]
    public async Task Stop_StopsAcceptingNewConnections()
    {
        await using var server = await ServerHarness.StartAsync(ServerHarness.PlainResults());
        var port = server.PortOf();
        await server.StopAsync();

        Assert.ThrowsAsync<System.Net.Sockets.SocketException>(async () => await RawMllpClient.ConnectAsync(port));
    }

    [Test]
    public async Task Server_RestartOnTheSamePort_ServesAgain()
    {
        var first = await ServerHarness.StartAsync(ServerHarness.PlainResults());
        var port = first.PortOf();
        await using (var client = await RawMllpClient.ConnectAsync(port))
        {
            await client.SendAsync(Hl7Samples.Message(controlId: "R-1"));
            await client.ReadAckAsync();
        }

        await first.DisposeAsync();

        await using var second = await ServerHarness.StartAsync(ServerHarness.PlainResults(listen: $"127.0.0.1:{port}"));
        await using var again = await RawMllpClient.ConnectAsync(port);
        await again.SendAsync(Hl7Samples.Message(controlId: "R-2"));
        var ack = await again.ReadAckAsync();

        Assert.That(ack?.ControlId, Is.EqualTo("R-2"));
    }

    [Test]
    public async Task Server_Metrics_CountMessagesAcksConnectionsAndFramingErrors()
    {
        var counters = new Dictionary<string, long>();
        var gate = new object();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == MllpTelemetry.Name)
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            var key = instrument.Name + string.Concat(tags.ToArray().OrderBy(t => t.Key).Select(t => $"|{t.Key}={t.Value}"));
            lock (gate)
            {
                counters[key] = counters.GetValueOrDefault(key) + value;
            }
        });
        listener.SetMeasurementEventCallback<double>((instrument, _, tags, _) =>
        {
            var key = instrument.Name + "|count" + string.Concat(tags.ToArray().OrderBy(t => t.Key).Select(t => $"|{t.Key}={t.Value}"));
            lock (gate)
            {
                counters[key] = counters.GetValueOrDefault(key) + 1;
            }
        });
        listener.Start();

        var handler = new RecordingHandler((m, _) => Task.FromResult(m.Header.ControlId == "M-2" ? MllpHandlerResult.Error("no") : MllpHandlerResult.Accept()));
        await using var server = await ServerHarness.StartAsync(ServerHarness.PlainResults(), handler);
        await using (var client = await RawMllpClient.ConnectAsync(server.PortOf()))
        {
            await client.SendAsync(Hl7Samples.Message(controlId: "M-1"));
            await client.ReadAckAsync();
            await client.SendAsync(Hl7Samples.Message(controlId: "M-2"));
            await client.ReadAckAsync();
            await client.SendRawBytesAsync(Concat(Ascii("junk"), Frame(Hl7Samples.Message(controlId: "M-3"))));
            await client.ReadAckAsync();
            await client.SendAsync(Hl7Samples.Message(type: "SIU^S12", controlId: "M-4"));
            await client.ReadAckAsync();
        }

        await Task.Delay(300);
        listener.RecordObservableInstruments();
        Dictionary<string, long> snapshot;
        lock (gate)
        {
            snapshot = new Dictionary<string, long>(counters);
        }

        long Get(string name, params string[] tags) =>
            snapshot.GetValueOrDefault(name + string.Concat(tags.OrderBy(t => t, StringComparer.Ordinal).Select(t => "|" + t)));

        Assert.Multiple(() =>
        {
            Assert.That(Get("mllp.messages.received", "mllp.feed=Results", "mllp.partner=P"), Is.EqualTo(3));
            Assert.That(Get("mllp.acks.sent", "mllp.ack.code=AA", "mllp.feed=Results", "mllp.partner=P"), Is.EqualTo(2));
            Assert.That(Get("mllp.acks.sent", "mllp.ack.code=AE", "mllp.feed=Results", "mllp.partner=P"), Is.EqualTo(1));
            Assert.That(Get("mllp.acks.sent", "mllp.ack.code=AR", "mllp.feed=none", "mllp.partner=none"), Is.EqualTo(1));
            Assert.That(Get("mllp.framing.errors", "mllp.reason=junk"), Is.EqualTo(1));
            Assert.That(Get("mllp.handler.duration|count", "mllp.feed=Results", "mllp.partner=P"), Is.EqualTo(3));
            Assert.That(Get("mllp.connections.active"), Is.Zero, "every connection that opened has closed");
        });
    }
}
