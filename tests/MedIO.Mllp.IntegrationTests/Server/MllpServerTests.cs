using System.Text;
using MedIO.Mllp.Acks;
using MedIO.Mllp.Configuration;
using MedIO.Mllp.IntegrationTests.Support;
using MedIO.Mllp.Server;
using Microsoft.Extensions.Logging;
using static MedIO.Mllp.IntegrationTests.Support.Wire;

namespace MedIO.Mllp.IntegrationTests.Server;

[TestFixture]
public class MllpServerTests
{
    private static Task<ServerHarness> Start(
        Action<MllpFeedOptions>? feed = null,
        RecordingHandler? handler = null,
        Action<MllpOptions>? root = null) =>
        ServerHarness.StartAsync(ServerHarness.PlainResults(feed, root), handler);

    private static async Task<ReceivedAck?> Exchange(RawMllpClient client, string message, Encoding? encoding = null)
    {
        await client.SendAsync(message, encoding);
        return await client.ReadAckAsync();
    }

    [Test]
    public async Task Server_ValidMessage_AcceptsWithAaEchoingControlId()
    {
        await using var server = await Start();
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        var ack = await Exchange(client, Hl7Samples.Message(controlId: "C-100"));

        Assert.Multiple(() =>
        {
            Assert.That(ack?.Code, Is.EqualTo(AckCode.AA));
            Assert.That(ack?.ControlId, Is.EqualTo("C-100"));
            Assert.That(ack?.Text, Does.StartWith(@"MSH|^~\&|MEDIO|HOSP|LABAPP|LABFAC|"));
        });
    }

    [Test]
    public async Task Server_ValidMessage_HandlerReceivesRoutedMessage()
    {
        await using var server = await Start();
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        await Exchange(client, Hl7Samples.Message(controlId: "C-101", patientId: "PAT-77"));

        var message = server.Handler.Received.Single();
        Assert.Multiple(() =>
        {
            Assert.That(message.Partner, Is.EqualTo("P"));
            Assert.That(message.Feed, Is.EqualTo("Results"));
            Assert.That(message.Header.ControlId, Is.EqualTo("C-101"));
            Assert.That(message.Header.MessageType, Is.EqualTo("ORU^R01^ORU_R01"));
            Assert.That(message.Header.PatientId, Is.EqualTo("PAT-77"));
            Assert.That(message.Text, Does.Contain("PID|1||PAT-77^^^HOSP^MR"));
            Assert.That(message.RemoteEndPoint, Is.Not.Null);
            Assert.That(message.ToString(), Does.Not.Contain("PAT-77"));
        });
    }

    [Test]
    public async Task Server_HandlerReturnsError_AnswersAeWithReasonInErr()
    {
        var handler = new RecordingHandler((_, _) => Task.FromResult(MllpHandlerResult.Error("bad data")));
        await using var server = await Start(handler: handler);
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        var ack = await Exchange(client, Hl7Samples.Message());

        Assert.Multiple(() =>
        {
            Assert.That(ack?.Code, Is.EqualTo(AckCode.AE));
            Assert.That(ack?.Text, Does.Contain("ERR|||207^bad data^HL70357|E"));
        });
    }

    [Test]
    public async Task Server_HandlerReturnsReject_AnswersAr()
    {
        var handler = new RecordingHandler((_, _) => Task.FromResult(MllpHandlerResult.Reject("try later")));
        await using var server = await Start(handler: handler);
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        var ack = await Exchange(client, Hl7Samples.Message());

        Assert.That(ack?.Code, Is.EqualTo(AckCode.AR));
    }

    [Test]
    public async Task Server_HandlerThrows_AnswersAeWithoutLeakingTheExceptionMessage()
    {
        var handler = new RecordingHandler((_, _) => throw new InvalidOperationException("SECRET-DETAIL"));
        await using var server = await Start(handler: handler);
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        var ack = await Exchange(client, Hl7Samples.Message());

        Assert.Multiple(() =>
        {
            Assert.That(ack?.Code, Is.EqualTo(AckCode.AE));
            Assert.That(ack?.Text, Does.Not.Contain("SECRET-DETAIL"));
        });
    }

    [Test]
    public async Task Server_HandlerReturnsFaultedTask_AnswersAe()
    {
        var handler = new RecordingHandler(async (_, _) =>
        {
            await Task.Yield();
            throw new InvalidOperationException("boom");
        });
        await using var server = await Start(handler: handler);
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        var ack = await Exchange(client, Hl7Samples.Message());

        Assert.That(ack?.Code, Is.EqualTo(AckCode.AE));
    }

    [Test]
    public async Task Server_HandlerExceedsTimeout_AnswersAeAndCancelsHandlerToken()
    {
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new RecordingHandler(async (_, ct) =>
        {
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException)
            {
                cancelled.TrySetResult();
                throw;
            }

            return MllpHandlerResult.Accept();
        });
        await using var server = await Start(f => f.HandlerTimeout = TimeSpan.FromMilliseconds(200), handler);
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        var ack = await Exchange(client, Hl7Samples.Message());

        Assert.Multiple(() =>
        {
            Assert.That(ack?.Code, Is.EqualTo(AckCode.AE));
            Assert.That(cancelled.Task.Wait(TimeSpan.FromSeconds(5)), Is.True);
        });
    }

    [Test]
    public async Task Server_AfterHandlerTimeout_ConnectionStaysUsable()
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
        await using var server = await Start(f => f.HandlerTimeout = TimeSpan.FromMilliseconds(150), handler);
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        var timedOut = await Exchange(client, Hl7Samples.Message(controlId: "C-1"));
        var next = await Exchange(client, Hl7Samples.Message(controlId: "C-2"));

        Assert.Multiple(() =>
        {
            Assert.That(timedOut?.Code, Is.EqualTo(AckCode.AE));
            Assert.That(next?.Code, Is.EqualTo(AckCode.AA));
            Assert.That(next?.ControlId, Is.EqualTo("C-2"));
        });
    }

    [Test]
    public async Task Server_NoFeedMatchesMessageType_AnswersArAndSkipsHandler()
    {
        await using var server = await Start();
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        var ack = await Exchange(client, Hl7Samples.Message(type: "SIU^S12", controlId: "C-9"));

        Assert.Multiple(() =>
        {
            Assert.That(ack?.Code, Is.EqualTo(AckCode.AR));
            Assert.That(ack?.ControlId, Is.EqualTo("C-9"));
            Assert.That(ack?.Text, Does.Contain("ERR|||200^"));
            Assert.That(server.Handler.Received, Is.Empty);
            Assert.That(server.Logs.Entries, Has.Some.Matches<(LogLevel Level, string Text)>(e => e.Level == LogLevel.Warning && e.Text.Contains("SIU^S12")));
        });
    }

    [Test]
    public async Task Server_AfterArForNoMatch_ConnectionKeepsServing()
    {
        await using var server = await Start();
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        await Exchange(client, Hl7Samples.Message(type: "SIU^S12"));
        var ack = await Exchange(client, Hl7Samples.Message(controlId: "C-2"));

        Assert.That(ack?.Code, Is.EqualTo(AckCode.AA));
    }

    [Test]
    public async Task Server_MessageWithoutMsh_ClosesTheConnection()
    {
        await using var server = await Start();
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        await client.SendAsync("PID|1||X\r");

        Assert.That(await client.WaitForCloseAsync(), Is.True);
        Assert.That(server.Handler.Received, Is.Empty);
    }

    [Test]
    public async Task Server_MshWithoutControlId_ClosesTheConnection()
    {
        await using var server = await Start();
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        await client.SendAsync(Hl7Samples.Message(controlId: string.Empty));

        Assert.That(await client.WaitForCloseAsync(), Is.True);
    }

    [Test]
    public async Task Server_FrameOverMaxMessageBytes_ClosesTheConnectionWithoutCallingHandler()
    {
        await using var server = await Start(f => f.MaxMessageBytes = 512);
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        await client.SendAsync(Hl7Samples.Message(extraSegment: "NTE|1||" + new string('x', 600)));

        Assert.Multiple(async () =>
        {
            Assert.That(await client.WaitForCloseAsync(), Is.True);
            Assert.That(server.Handler.Received, Is.Empty);
        });
    }

    [Test]
    public async Task Server_JunkBeforeFrame_IsSkippedAndMessageHandled()
    {
        await using var server = await Start();
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        await client.SendRawBytesAsync(Concat(Ascii("noise"), Frame(Hl7Samples.Message(controlId: "C-5"))));
        var ack = await client.ReadAckAsync();

        Assert.That(ack?.ControlId, Is.EqualTo("C-5"));
    }

    [Test]
    public async Task Server_TwoFramesInOneWrite_AcksBothInOrder()
    {
        await using var server = await Start();
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        await client.SendRawBytesAsync(Concat(Frame(Hl7Samples.Message(controlId: "A-1")), Frame(Hl7Samples.Message(controlId: "A-2"))));
        var first = await client.ReadAckAsync();
        var second = await client.ReadAckAsync();

        Assert.Multiple(() =>
        {
            Assert.That(first?.ControlId, Is.EqualTo("A-1"));
            Assert.That(second?.ControlId, Is.EqualTo("A-2"));
        });
    }

    [Test]
    public async Task Server_NextFrameIsReadOnlyAfterTheAckIsWritten()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new RecordingHandler(async (_, _) =>
        {
            await release.Task;
            return MllpHandlerResult.Accept();
        });
        await using var server = await Start(handler: handler);
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        await client.SendRawBytesAsync(Concat(Frame(Hl7Samples.Message(controlId: "B-1")), Frame(Hl7Samples.Message(controlId: "B-2"))));
        await Task.Delay(300);
        var receivedWhileBlocked = server.Handler.Received.Count;
        release.SetResult();
        var first = await client.ReadAckAsync();
        var second = await client.ReadAckAsync();

        Assert.Multiple(() =>
        {
            Assert.That(receivedWhileBlocked, Is.EqualTo(1));
            Assert.That(first?.ControlId, Is.EqualTo("B-1"));
            Assert.That(second?.ControlId, Is.EqualTo("B-2"));
        });
    }

    [Test]
    public async Task Server_IdleConnection_IsClosedAfterIdleReadTimeout()
    {
        await using var server = await Start(f => f.IdleReadTimeout = TimeSpan.FromMilliseconds(300));
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        Assert.That(await client.WaitForCloseAsync(TimeSpan.FromSeconds(5)), Is.True);
    }

    [Test]
    public async Task Server_OverMaxConnections_ClosesTheExtraConnectionImmediately()
    {
        await using var server = await Start(root: o => o.MaxConnections = 1);
        await using var first = await RawMllpClient.ConnectAsync(server.PortOf());
        Assert.That((await Exchange(first, Hl7Samples.Message(controlId: "C-1")))?.Code, Is.EqualTo(AckCode.AA));

        await using var second = await RawMllpClient.ConnectAsync(server.PortOf());

        Assert.That(await second.WaitForCloseAsync(), Is.True);
        Assert.That((await Exchange(first, Hl7Samples.Message(controlId: "C-2")))?.Code, Is.EqualTo(AckCode.AA));
    }

    [Test]
    public async Task Server_SlotIsFreedWhenAConnectionCloses()
    {
        await using var server = await Start(root: o => o.MaxConnections = 1);
        var first = await RawMllpClient.ConnectAsync(server.PortOf());
        await Exchange(first, Hl7Samples.Message(controlId: "C-1"));
        await first.DisposeAsync();
        await Task.Delay(300);

        await using var second = await RawMllpClient.ConnectAsync(server.PortOf());
        var ack = await Exchange(second, Hl7Samples.Message(controlId: "C-2"));

        Assert.That(ack?.Code, Is.EqualTo(AckCode.AA));
    }

    [Test]
    public async Task Server_Iso88591Message_DecodesWithMsh18AndAcksInTheSameEncoding()
    {
        await using var server = await Start();
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());
        var message = Hl7Samples.Message(charset: "8859/1", extraSegment: "NTE|1||café");

        var ack = await Exchange(client, message, Encoding.Latin1);

        Assert.Multiple(() =>
        {
            Assert.That(server.Handler.Received.Single().Text, Does.Contain("café"));
            Assert.That(ack?.Code, Is.EqualTo(AckCode.AA));
            Assert.That(ack?.Text, Does.Contain("|8859/1"));
        });
    }

    [Test]
    public async Task Server_BlankMsh18_UsesTheFeedEncoding()
    {
        await using var server = await Start(f => f.Encoding = MessageEncoding.Windows1252);
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        await Exchange(client, Hl7Samples.Message(extraSegment: "NTE|1||price €5"), Encoding.GetEncoding(1252));

        Assert.That(server.Handler.Received.Single().Text, Does.Contain("price €5"));
    }

    [Test]
    public async Task Server_Msh18DeclaresUtf8_OverridesTheFeedEncoding()
    {
        await using var server = await Start(f => f.Encoding = MessageEncoding.Iso88591);
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        await Exchange(client, Hl7Samples.Message(charset: "UNICODE UTF-8", extraSegment: "NTE|1||Zoë"), new UTF8Encoding(false));

        Assert.That(server.Handler.Received.Single().Text, Does.Contain("Zoë"));
    }

    [Test]
    public async Task Server_UnsupportedMsh18_AnswersArWithoutCallingHandler()
    {
        await using var server = await Start();
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        var ack = await Exchange(client, Hl7Samples.Message(charset: "8859/15", controlId: "C-7"));

        Assert.Multiple(() =>
        {
            Assert.That(ack?.Code, Is.EqualTo(AckCode.AR));
            Assert.That(ack?.ControlId, Is.EqualTo("C-7"));
            Assert.That(server.Handler.Received, Is.Empty);
        });
    }

    [Test]
    public async Task Server_BytesInvalidForDeclaredEncoding_AnswersArWithoutCallingHandler()
    {
        await using var server = await Start();
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());
        var bad = Concat(Ascii(Hl7Samples.Message(charset: "UNICODE UTF-8", controlId: "C-8")), [0xFF, 0xFE]);

        await client.SendRawBytesAsync(Frame(bad));
        var ack = await client.ReadAckAsync();

        Assert.Multiple(() =>
        {
            Assert.That(ack?.Code, Is.EqualTo(AckCode.AR));
            Assert.That(server.Handler.Received, Is.Empty);
        });
    }

    [Test]
    public async Task Server_SharedPort_RoutesBySendingApplication()
    {
        Action<MllpOptions> configure = o =>
        {
            foreach (var (partner, app) in new[] { ("A", "LABA"), ("B", "LABB") })
            {
                o.Partners[partner] = new MllpPartnerOptions
                {
                    Listen = "127.0.0.1:0",
                    Transport = MllpTransport.PlainTcp,
                    AllowPlainTcp = true,
                    SendingApplication = app,
                    Feeds = { ["Results"] = new MllpFeedOptions { Preset = "Results" } },
                };
            }
        };
        await using var server = await ServerHarness.StartAsync(configure);
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf("A"));

        await Exchange(client, Hl7Samples.Message(app: "LABA", controlId: "X-1"));
        await Exchange(client, Hl7Samples.Message(app: "LABB", controlId: "X-2"));
        var unknown = await Exchange(client, Hl7Samples.Message(app: "NOBODY", controlId: "X-3"));

        var byId = server.Handler.Received.ToDictionary(m => m.Header.ControlId, m => m.Partner);
        Assert.Multiple(() =>
        {
            Assert.That(server.PortOf("A"), Is.EqualTo(server.PortOf("B")));
            Assert.That(byId["X-1"], Is.EqualTo("A"));
            Assert.That(byId["X-2"], Is.EqualTo("B"));
            Assert.That(unknown?.Code, Is.EqualTo(AckCode.AR));
        });
    }

    [Test]
    public async Task Server_FeedWithOwnPort_ServesOnlyItsOwnFeed()
    {
        var results = FreePort();
        var orders = FreePort();
        Action<MllpOptions> configure = o => o.Partners["P"] = new MllpPartnerOptions
        {
            Transport = MllpTransport.PlainTcp,
            AllowPlainTcp = true,
            Feeds =
            {
                ["Results"] = new MllpFeedOptions { Preset = "Results", Listen = $"127.0.0.1:{results}" },
                ["Orders"] = new MllpFeedOptions { Preset = "Orders", Listen = $"127.0.0.1:{orders}" },
            },
        };
        await using var server = await ServerHarness.StartAsync(configure);
        await using var resultsClient = await RawMllpClient.ConnectAsync(results);

        var matched = await Exchange(resultsClient, Hl7Samples.Message(type: "ORU^R01", controlId: "R-1"));
        var wrongPort = await Exchange(resultsClient, Hl7Samples.Message(type: "ORM^O01", controlId: "R-2"));

        Assert.Multiple(() =>
        {
            Assert.That(server.PortOf("P", "Results"), Is.EqualTo(results));
            Assert.That(server.PortOf("P", "Orders"), Is.EqualTo(orders));
            Assert.That(matched?.Code, Is.EqualTo(AckCode.AA));
            Assert.That(wrongPort?.Code, Is.EqualTo(AckCode.AR));
        });
    }

    [Test]
    public async Task Server_Messages_NeverPutPhiInLogs()
    {
        var handler = new RecordingHandler((m, _) => Task.FromResult(m.Header.ControlId == "LOG-2" ? MllpHandlerResult.Error("rejected by rule") : MllpHandlerResult.Accept()));
        await using var server = await Start(handler: handler);
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        await Exchange(client, Hl7Samples.Message(controlId: "LOG-1", patientId: "PHI-MARKER-777"));
        await Exchange(client, Hl7Samples.Message(controlId: "LOG-2", patientId: "PHI-MARKER-777"));
        await Exchange(client, Hl7Samples.Message(type: "SIU^S12", controlId: "LOG-3", patientId: "PHI-MARKER-777"));
        await client.SendAsync(Hl7Samples.Message(controlId: "LOG-4", patientId: "PHI-MARKER-777").Replace("MSH|", "XXX|", StringComparison.Ordinal));
        await client.WaitForCloseAsync();

        var all = string.Join("\n", server.Logs.Lines);
        Assert.Multiple(() =>
        {
            Assert.That(all, Does.Not.Contain("PHI-MARKER-777"));
            Assert.That(all, Does.Not.Contain("TESTPATIENT"));
            Assert.That(all, Does.Contain("LOG-3"));
        });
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
