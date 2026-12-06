using System.Collections.Concurrent;
using System.Text;
using MedIO.Mllp.Acks;
using MedIO.Mllp.Client;
using MedIO.Mllp.Configuration;
using MedIO.Mllp.IntegrationTests.Support;
using MedIO.Mllp.Server;
using static MedIO.Mllp.IntegrationTests.Support.Wire;

namespace MedIO.Mllp.IntegrationTests.Client;

[TestFixture]
public class MllpClientTests
{
    private static Task<ServerHarness> StartServer(RecordingHandler? handler = null, Action<MllpFeedOptions>? feed = null, Action<MllpOptions>? root = null) =>
        ServerHarness.StartAsync(ServerHarness.PlainResults(feed, root), handler);

    private static ClientHarness ClientTo(ServerHarness server, Action<MllpFeedOptions>? feed = null, Action<MllpOptions>? root = null) =>
        ClientHarness.Create(ClientHarness.PlainTo(server.PortOf(), feed, root));

    private static string Nte(MllpMessage message) =>
        message.Text.Split('\r').FirstOrDefault(s => s.StartsWith("NTE|", StringComparison.Ordinal))?.Split('|')[3] ?? string.Empty;

    [Test]
    public async Task SendAsync_ValidMessage_ReturnsAaWithRoundTripAndAttempts()
    {
        await using var server = await StartServer();
        await using var clients = ClientTo(server);

        var result = await clients.Client().SendAsync(Hl7Samples.Message(controlId: "S-1"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Code, Is.EqualTo(AckCode.AA));
            Assert.That(result.RawAck, Does.Contain("MSA|AA|S-1"));
            Assert.That(result.RoundTrip, Is.GreaterThan(TimeSpan.Zero));
            Assert.That(result.Attempts, Is.EqualTo(1));
            Assert.That(result.ToString(), Does.Not.Contain("MSA|"));
            Assert.That(server.Handler.Received.Single().Header.ControlId, Is.EqualTo("S-1"));
        });
    }

    [Test]
    public async Task SendAsync_HandlerAnswersAe_ReturnsAeWithoutRetrying()
    {
        var handler = new RecordingHandler((_, _) => Task.FromResult(MllpHandlerResult.Error("bad data")));
        await using var server = await StartServer(handler);
        await using var clients = ClientTo(server);

        var result = await clients.Client().SendAsync(Hl7Samples.Message(), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Code, Is.EqualTo(AckCode.AE));
            Assert.That(result.Attempts, Is.EqualTo(1));
            Assert.That(server.Handler.Received, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task SendAsync_HandlerTimesOutOnTheServer_ReturnsAe()
    {
        var handler = new RecordingHandler(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return MllpHandlerResult.Accept();
        });
        await using var server = await StartServer(handler, f => f.HandlerTimeout = TimeSpan.FromMilliseconds(150));
        await using var clients = ClientTo(server);

        var result = await clients.Client().SendAsync(Hl7Samples.Message(), CancellationToken.None);

        Assert.That(result.Code, Is.EqualTo(AckCode.AE));
    }

    [Test]
    public async Task SendAsync_HandlerAnswersAr_RetriesUntilMaxRetriesThenReturnsAr()
    {
        var handler = new RecordingHandler((_, _) => Task.FromResult(MllpHandlerResult.Reject("busy")));
        await using var server = await StartServer(handler);
        await using var clients = ClientTo(server, f => f.MaxRetries = 2);

        var result = await clients.Client().SendAsync(Hl7Samples.Message(controlId: "R-1"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Code, Is.EqualTo(AckCode.AR));
            Assert.That(result.Attempts, Is.EqualTo(3));
            Assert.That(server.Handler.Received, Has.Count.EqualTo(3));
        });
    }

    [Test]
    public async Task SendAsync_ArThenAa_SucceedsOnTheRetryWithTheSameControlId()
    {
        var calls = 0;
        var handler = new RecordingHandler((_, _) => Task.FromResult(Interlocked.Increment(ref calls) == 1 ? MllpHandlerResult.Reject("busy") : MllpHandlerResult.Accept()));
        await using var server = await StartServer(handler);
        await using var clients = ClientTo(server);

        var result = await clients.Client().SendAsync(Hl7Samples.Message(controlId: "R-2"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Code, Is.EqualTo(AckCode.AA));
            Assert.That(result.Attempts, Is.EqualTo(2));
            Assert.That(server.Handler.Received.Select(m => m.Header.ControlId), Is.All.EqualTo("R-2"));
        });
    }

    [Test]
    public async Task SendAsync_NoAckWithinTimeout_ClosesTheSocketRetriesOnANewConnectionThenThrows()
    {
        var handler = new RecordingHandler(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return MllpHandlerResult.Accept();
        });
        await using var server = await StartServer(handler, f => f.HandlerTimeout = TimeSpan.FromMinutes(5), o => o.ShutdownGracePeriod = TimeSpan.FromMilliseconds(200));
        await using var clients = ClientTo(server, f => { f.AckTimeout = TimeSpan.FromMilliseconds(250); f.MaxRetries = 1; });

        var ex = Assert.ThrowsAsync<MllpSendException>(async () => await clients.Client().SendAsync(Hl7Samples.Message(), CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(ex!.Attempts, Is.EqualTo(2));
            Assert.That(server.Handler.Received, Has.Count.EqualTo(2));
            Assert.That(server.Handler.Received.Select(m => m.ConnectionId).Distinct().Count(), Is.EqualTo(2), "a connection that missed its ACK is never reused");
        });
    }

    [Test]
    public async Task SendAsync_AckForADifferentControlId_ThrowsProtocolErrorAndClosesTheConnection()
    {
        await using var fake = new FakeAckServer(_ => Frame("MSH|^~\\&|A|B|C|D|2026||ACK|X1|P|2.5\rMSA|AA|WRONG-ID\r")[1..^2]);
        await using var clients = ClientHarness.Create(ClientHarness.PlainTo(fake.Port));

        var ex = Assert.ThrowsAsync<MllpProtocolException>(async () => await clients.Client().SendAsync(Hl7Samples.Message(controlId: "RIGHT-ID"), CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(ex!.Message, Does.Not.Contain("PAT-0001"));
            Assert.That(fake.Received, Has.Count.EqualTo(1), "a protocol error is not retried");
        });
    }

    [Test]
    public async Task SendAsync_AfterAProtocolError_NextSendUsesAFreshConnection()
    {
        var first = true;
        await using var fake = new FakeAckServer(text =>
        {
            var id = text.Split('\r')[0].Split('|')[9];
            var ackedId = first ? "WRONG" : id;
            first = false;
            return Ascii($"MSH|^~\\&|A|B|C|D|2026||ACK|X1|P|2.5\rMSA|AA|{ackedId}\r");
        });
        await using var clients = ClientHarness.Create(ClientHarness.PlainTo(fake.Port));
        Assert.ThrowsAsync<MllpProtocolException>(async () => await clients.Client().SendAsync(Hl7Samples.Message(controlId: "P-1"), CancellationToken.None));

        var result = await clients.Client().SendAsync(Hl7Samples.Message(controlId: "P-2"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Code, Is.EqualTo(AckCode.AA));
            Assert.That(fake.Connections, Is.EqualTo(2));
        });
    }

    [Test]
    public async Task SendAsync_ReplyThatIsNotAnAck_ThrowsProtocolError()
    {
        await using var fake = new FakeAckServer(_ => Ascii("MSH|^~\\&|A|B|C|D|2026||ADT^A01|X1|P|2.5\r"));
        await using var clients = ClientHarness.Create(ClientHarness.PlainTo(fake.Port));

        Assert.ThrowsAsync<MllpProtocolException>(async () => await clients.Client().SendAsync(Hl7Samples.Message(), CancellationToken.None));
    }

    [Test]
    public async Task SendAsync_NothingListening_RetriesWithBackoffThenThrows()
    {
        var port = FreePort();
        await using var clients = ClientHarness.Create(ClientHarness.PlainTo(port, f => f.MaxRetries = 3));
        using var metrics = new MetricsCollector();

        var ex = Assert.ThrowsAsync<MllpSendException>(async () => await clients.Client().SendAsync(Hl7Samples.Message(), CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(ex!.Attempts, Is.EqualTo(4));
            Assert.That(ex.InnerException, Is.Not.Null);
            Assert.That(metrics.Get("mllp.retries", "mllp.feed=Results", "mllp.partner=P"), Is.EqualTo(3));
        });
    }

    [Test]
    public async Task SendAsync_ServerRestartsMidStream_ReconnectsAndDelivers()
    {
        var first = await ServerHarness.StartAsync(ServerHarness.PlainResults());
        var port = first.PortOf();
        await using var clients = ClientHarness.Create(ClientHarness.PlainTo(port, f => f.MaxRetries = 30));
        using var metrics = new MetricsCollector();
        var client = clients.Client();
        Assert.That((await client.SendAsync(Hl7Samples.Message(controlId: "RS-1"), CancellationToken.None)).Code, Is.EqualTo(AckCode.AA));
        await first.DisposeAsync();

        var restart = Task.Run(async () =>
        {
            await Task.Delay(400);
            return await ServerHarness.StartAsync(ServerHarness.PlainResults(listen: $"127.0.0.1:{port}"));
        });
        var result = await client.SendAsync(Hl7Samples.Message(controlId: "RS-2"), CancellationToken.None);
        await using var second = await restart;

        Assert.Multiple(() =>
        {
            Assert.That(result.Code, Is.EqualTo(AckCode.AA));
            Assert.That(second.Handler.Received.Single().Header.ControlId, Is.EqualTo("RS-2"));
            Assert.That(metrics.Get("mllp.reconnects", "mllp.feed=Results", "mllp.partner=P"), Is.GreaterThanOrEqualTo(1));
        });
    }

    [Test]
    public async Task SendAsync_ConnectsLazilyAndReusesTheConnection()
    {
        await using var server = await StartServer();
        await using var clients = ClientTo(server);
        var client = clients.Client();
        await Task.Delay(100);
        var before = server.Handler.Received.Count;

        await client.SendAsync(Hl7Samples.Message(controlId: "L-1"), CancellationToken.None);
        await client.SendAsync(Hl7Samples.Message(controlId: "L-2"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(before, Is.Zero);
            Assert.That(server.Handler.Received.Select(m => m.ConnectionId).Distinct().Count(), Is.EqualTo(1));
        });
    }

    [Test]
    public async Task Get_NothingListening_DoesNotConnectUntilTheFirstSend()
    {
        await using var clients = ClientHarness.Create(ClientHarness.PlainTo(FreePort()));

        Assert.DoesNotThrow(() => clients.Client());
    }

    [Test]
    public async Task SendAsync_ConcurrentCallsOnOneConnection_AreSentOneAtATimeInCallOrder()
    {
        var inFlight = 0;
        var maxInFlight = 0;
        var handler = new RecordingHandler(async (_, _) =>
        {
            var now = Interlocked.Increment(ref inFlight);
            InterlockedMax(ref maxInFlight, now);
            await Task.Delay(5, CancellationToken.None);
            Interlocked.Decrement(ref inFlight);
            return MllpHandlerResult.Accept();
        });
        await using var server = await StartServer(handler);
        await using var clients = ClientTo(server);
        var client = clients.Client();

        var sends = Enumerable.Range(0, 20)
            .Select(i => client.SendAsync(Hl7Samples.Message(controlId: $"O-{i:D2}"), CancellationToken.None).AsTask())
            .ToArray();
        await Task.WhenAll(sends);

        Assert.Multiple(() =>
        {
            Assert.That(maxInFlight, Is.EqualTo(1));
            Assert.That(server.Handler.Received.Select(m => m.Header.ControlId), Is.EqualTo(Enumerable.Range(0, 20).Select(i => $"O-{i:D2}")));
        });
    }

    [Test]
    public async Task SendAsync_ThreeConnections_KeepEachPatientsMessagesInOrderOnOneConnection()
    {
        var rng = new Random(7);
        var handler = new RecordingHandler(async (_, _) =>
        {
            await Task.Delay(rng.Next(0, 4), CancellationToken.None);
            return MllpHandlerResult.Accept();
        });
        await using var server = await StartServer(handler);
        await using var clients = ClientTo(server, f => f.Connections = 3);
        var client = clients.Client();
        const int patients = 8;
        const int perPatient = 12;

        await Task.WhenAll(Enumerable.Range(0, patients).Select(async p =>
        {
            for (var n = 0; n < perPatient; n++)
            {
                var message = Hl7Samples.Message(controlId: $"P{p}-{n:D2}", patientId: $"PAT-{p:D3}", extraSegment: $"NTE|1||{n:D2}");
                var result = await client.SendAsync(message, CancellationToken.None);
                Assert.That(result.Code, Is.EqualTo(AckCode.AA));
            }
        }));

        var received = server.Handler.Received.ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(received, Has.Length.EqualTo(patients * perPatient));
            foreach (var group in received.GroupBy(m => m.Header.PatientId))
            {
                Assert.That(group.Select(Nte).ToArray(), Is.EqualTo(Enumerable.Range(0, perPatient).Select(n => $"{n:D2}").ToArray()), $"order for {group.Key}");
                Assert.That(group.Select(m => m.ConnectionId).Distinct().Count(), Is.EqualTo(1), $"connection for {group.Key}");
            }

            Assert.That(received.Select(m => m.ConnectionId).Distinct().Count(), Is.GreaterThan(1), "work spread over several connections");
            Assert.That(received.Select(m => m.ConnectionId).Distinct().Count(), Is.LessThanOrEqualTo(3));
        });
    }

    [Test]
    public async Task SendAsync_VisitKeyedFeed_RoutesByVisitNumber()
    {
        await using var server = await StartServer();
        await using var clients = ClientTo(server, f => { f.Connections = 3; f.PartitionKey = PartitionKeyField.Pv119; });
        var client = clients.Client();

        // Same visit, different patients: must stay on one connection.
        foreach (var patient in new[] { "A", "B", "C", "D", "E", "F" })
        {
            await client.SendAsync(Hl7Samples.Message(patientId: $"PAT-{patient}", extraSegment: "PV1|1|I|W|||||||||||||||||VISIT-9"), CancellationToken.None);
        }

        Assert.That(server.Handler.Received.Select(m => m.ConnectionId).Distinct().Count(), Is.EqualTo(1));
    }

    [Test]
    public async Task SendAsync_Iso88591Feed_EncodesNonAsciiTextWithTheFeedEncoding()
    {
        await using var server = await StartServer(feed: f => f.Encoding = MessageEncoding.Iso88591);
        await using var clients = ClientTo(server, f => f.Encoding = MessageEncoding.Iso88591);

        await clients.Client().SendAsync(Hl7Samples.Message(extraSegment: "NTE|1||café"), CancellationToken.None);

        Assert.That(server.Handler.Received.Single().Text, Does.Contain("café"));
    }

    [Test]
    public async Task SendAsync_Msh18Utf8_EncodesWithUtf8EvenWhenTheFeedDefaultsDiffer()
    {
        await using var server = await StartServer(feed: f => f.Encoding = MessageEncoding.Iso88591);
        await using var clients = ClientTo(server, f => f.Encoding = MessageEncoding.Iso88591);

        await clients.Client().SendAsync(Hl7Samples.Message(charset: "UNICODE UTF-8", extraSegment: "NTE|1||Zoë 中"), CancellationToken.None);

        Assert.That(server.Handler.Received.Single().Text, Does.Contain("Zoë 中"));
    }

    [Test]
    public async Task SendAsync_RejectedMessage_ExceptionNeverCarriesMessageContent()
    {
        await using var clients = ClientHarness.Create(ClientHarness.PlainTo(FreePort(), f => f.Encoding = MessageEncoding.Ascii));

        var unencodable = Assert.ThrowsAsync<ArgumentException>(async () =>
            await clients.Client().SendAsync(Hl7Samples.Message(patientId: "PHI-EXC-1", extraSegment: "NTE|1||café"), CancellationToken.None));
        var notHl7 = Assert.ThrowsAsync<ArgumentException>(async () =>
            await clients.Client().SendAsync("PID|1||PHI-EXC-2\r", CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(unencodable!.InnerException, Is.Null, "the encoder's own exception names the offending character");
            Assert.That(unencodable.ToString(), Does.Not.Contain("PHI-EXC-1").And.Not.Contain("00E9").And.Not.Contain("caf"));
            Assert.That(notHl7!.InnerException, Is.Null);
            Assert.That(notHl7.ToString(), Does.Not.Contain("PHI-EXC-2"));
        });
    }

    [Test]
    public async Task SendAsync_TextNotRepresentableInTheEncoding_ThrowsBeforeSending()
    {
        await using var server = await StartServer(feed: f => f.Encoding = MessageEncoding.Ascii);
        await using var clients = ClientTo(server, f => f.Encoding = MessageEncoding.Ascii);

        Assert.ThrowsAsync<ArgumentException>(async () =>
            await clients.Client().SendAsync(Hl7Samples.Message(extraSegment: "NTE|1||café"), CancellationToken.None));

        Assert.That(server.Handler.Received, Is.Empty);
    }

    [TestCase("")]
    [TestCase("PID|1||X\r")]
    public async Task SendAsync_NotAnHl7MessageWithMsh_ThrowsArgumentException(string message)
    {
        await using var clients = ClientHarness.Create(ClientHarness.PlainTo(FreePort()));

        Assert.ThrowsAsync<ArgumentException>(async () => await clients.Client().SendAsync(message, CancellationToken.None));
    }

    [Test]
    public async Task SendAsync_MessageWithoutControlId_ThrowsArgumentException()
    {
        await using var clients = ClientHarness.Create(ClientHarness.PlainTo(FreePort()));

        Assert.ThrowsAsync<ArgumentException>(async () => await clients.Client().SendAsync(Hl7Samples.Message(controlId: string.Empty), CancellationToken.None));
    }

    [Test]
    public async Task SendAsync_MessageOverMaxMessageBytes_ThrowsBeforeSending()
    {
        await using var server = await StartServer();
        await using var clients = ClientTo(server, f => f.MaxMessageBytes = 256);

        Assert.ThrowsAsync<ArgumentException>(async () =>
            await clients.Client().SendAsync(Hl7Samples.Message(extraSegment: "NTE|1||" + new string('x', 400)), CancellationToken.None));
    }

    [Test]
    public async Task SendAsync_CallerCancelsWhileWaitingForAck_ThrowsCanceledAndNextSendUsesANewConnection()
    {
        var first = true;
        var handler = new RecordingHandler(async (_, ct) =>
        {
            if (first)
            {
                first = false;
                await Task.Delay(Timeout.Infinite, ct);
            }

            return MllpHandlerResult.Accept();
        });
        await using var server = await StartServer(handler, f => f.HandlerTimeout = TimeSpan.FromMinutes(1), o => o.ShutdownGracePeriod = TimeSpan.FromMilliseconds(200));
        await using var clients = ClientTo(server);
        var client = clients.Client();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));

        Assert.CatchAsync<OperationCanceledException>(async () => await client.SendAsync(Hl7Samples.Message(controlId: "K-1"), cts.Token));
        var next = await client.SendAsync(Hl7Samples.Message(controlId: "K-2"), CancellationToken.None);

        var byId = server.Handler.Received.ToDictionary(m => m.Header.ControlId, m => m.ConnectionId);
        Assert.Multiple(() =>
        {
            Assert.That(next.Code, Is.EqualTo(AckCode.AA));
            Assert.That(byId["K-2"], Is.Not.EqualTo(byId["K-1"]), "the cancelled exchange's connection may still deliver a late ACK, so it is dropped");
        });
    }

    [Test]
    public async Task SendAsync_Metrics_CountSentMessagesAndRecordRoundTrips()
    {
        await using var server = await StartServer();
        await using var clients = ClientTo(server);
        using var metrics = new MetricsCollector();

        await clients.Client().SendAsync(Hl7Samples.Message(controlId: "MT-1"), CancellationToken.None);
        await clients.Client().SendAsync(Hl7Samples.Message(controlId: "MT-2"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(metrics.Get("mllp.messages.sent", "mllp.ack.code=AA", "mllp.feed=Results", "mllp.partner=P"), Is.EqualTo(2));
            Assert.That(metrics.Get("mllp.ack.duration|count", "mllp.feed=Results", "mllp.partner=P"), Is.EqualTo(2));
        });
    }

    [Test]
    public async Task Client_Logs_NeverContainPhi()
    {
        await using var fake = new FakeAckServer(_ => null);
        await using var clients = ClientHarness.Create(ClientHarness.PlainTo(fake.Port, f => { f.AckTimeout = TimeSpan.FromMilliseconds(150); f.MaxRetries = 1; }));

        Assert.ThrowsAsync<MllpSendException>(async () =>
            await clients.Client().SendAsync(Hl7Samples.Message(controlId: "LG-1", patientId: "PHI-MARKER-888"), CancellationToken.None));

        var all = string.Join("\n", clients.Logs.Lines);
        Assert.Multiple(() =>
        {
            Assert.That(all, Does.Not.Contain("PHI-MARKER-888"));
            Assert.That(all, Does.Not.Contain("TESTPATIENT"));
            Assert.That(all, Does.Contain("LG-1"));
        });
    }

    [Test]
    public async Task Get_SamePartnerAndFeed_ReturnsTheSameClient()
    {
        await using var clients = ClientHarness.Create(ClientHarness.PlainTo(FreePort()));

        Assert.That(clients.Client(), Is.SameAs(clients.Client("p", "results")));
    }

    [Test]
    public async Task Get_UnknownFeed_Throws()
    {
        await using var clients = ClientHarness.Create(ClientHarness.PlainTo(FreePort()));

        Assert.Throws<KeyNotFoundException>(() => clients.Factory.Get("P", "Nope"));
    }

    [Test]
    public async Task Get_FeedWithoutEndpoint_Throws()
    {
        await using var clients = ClientHarness.Create(o => o.Partners["P"] = new MllpPartnerOptions
        {
            Transport = MllpTransport.PlainTcp,
            AllowPlainTcp = true,
            Feeds = { ["Results"] = new MllpFeedOptions { Preset = "Results" } },
        });

        var ex = Assert.Throws<InvalidOperationException>(() => clients.Factory.Get("P", "Results"));

        Assert.That(ex!.Message, Does.Contain("Endpoint"));
    }

    [Test]
    public async Task SendAsync_AfterTheFactoryIsDisposed_ThrowsObjectDisposed()
    {
        var clients = ClientHarness.Create(ClientHarness.PlainTo(FreePort()));
        var client = clients.Client();
        await clients.DisposeAsync();

        Assert.ThrowsAsync<ObjectDisposedException>(async () => await client.SendAsync(Hl7Samples.Message(), CancellationToken.None));
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        do
        {
            current = Volatile.Read(ref target);
            if (value <= current)
            {
                return;
            }
        }
        while (Interlocked.CompareExchange(ref target, value, current) != current);
    }

    private static int FreePort()
    {
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        var port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }
}
