using System.Text;
using MedIO.Mllp.Acks;
using MedIO.Mllp.Configuration;
using MedIO.Mllp.IntegrationTests.Support;
using MedIO.Mllp.Server;
using Microsoft.Extensions.DependencyInjection;

namespace MedIO.Mllp.IntegrationTests.Server;

/// <summary>Enhanced acknowledgement mode, deferred application ACKs and MLLP Release 2, each on and off.</summary>
[TestFixture]
public class MllpServerOptionalFeaturesTests
{
    private static readonly TimeSpan s_quiet = TimeSpan.FromMilliseconds(400);

    private static Task<ServerHarness> Start(
        Action<MllpFeedOptions>? feed = null,
        RecordingHandler? handler = null,
        FakeStore? store = null,
        Action<MllpOptions>? root = null) =>
        ServerHarness.StartAsync(
            ServerHarness.PlainResults(
                f =>
                {
                    feed?.Invoke(f);
                    if (store is not null)
                    {
                        f.Store = "Fake";
                    }
                },
                root),
            handler,
            extend: (services, builder) =>
            {
                if (store is not null)
                {
                    services.AddSingleton(store);
                    builder.AddMllpMessageStore<FakeStore>("Fake");
                }
            });

    private static void Enhanced(MllpFeedOptions f) => f.AckMode = MllpAckMode.Enhanced;

    private static void Release2(MllpFeedOptions f) => f.MllpRelease2 = true;

    private static AckCode? CodeOf(byte[]? frame) =>
        frame is not null && AckParser.TryParse(Encoding.Latin1.GetString(frame), out var code, out _) ? code : null;

    /// <summary>Reads frames until none arrives within a short quiet period.</summary>
    private static async Task<List<string>> ReadAllAsync(RawMllpClient client, int expectAtLeast = 1)
    {
        var frames = new List<string>();
        while (true)
        {
            var frame = await client.TryReadPayloadAsync(frames.Count < expectAtLeast ? TimeSpan.FromSeconds(5) : s_quiet);
            if (frame is null)
            {
                return frames;
            }

            frames.Add(frame is [0x06] ? "ACK" : frame is [0x15] ? "NAK" : CodeOf(frame)?.ToString() ?? "?");
        }
    }

    private static async Task<List<string>> Exchange(ServerHarness server, string message, int expectAtLeast = 1)
    {
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());
        await client.SendAsync(message);
        return await ReadAllAsync(client, expectAtLeast);
    }

    // ---- default path unchanged -------------------------------------------------------------------------------------------------------------------------

    [Test]
    public async Task Default_OriginalFeed_AnswersOneAaEvenWhenTheMessageAsksForEnhanced()
    {
        await using var server = await Start();

        var frames = await Exchange(server, Hl7Samples.Message(controlId: "O-1", accept: "AL", application: "AL"));

        Assert.That(frames, Is.EqualTo(new[] { "AA" }));
    }

    [Test]
    public async Task Default_EnhancedFeedAndMessageAsksForNothing_AnswersOneOriginalAck()
    {
        await using var server = await Start(Enhanced);

        var frames = await Exchange(server, Hl7Samples.Message(controlId: "O-2"));

        Assert.That(frames, Is.EqualTo(new[] { "AA" }));
    }

    // ---- enhanced mode ----------------------------------------------------------------------------------------------------------------------------------

    [Test]
    public async Task Enhanced_AlAl_SendsCommitAckThenApplicationAck()
    {
        await using var server = await Start(Enhanced);

        var frames = await Exchange(server, Hl7Samples.Message(controlId: "E-1", accept: "AL", application: "AL"), expectAtLeast: 2);

        Assert.Multiple(() =>
        {
            Assert.That(frames, Is.EqualTo(new[] { "CA", "AA" }));
            Assert.That(server.Handler.Received, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task Enhanced_CommitAckOnly_StillRunsTheHandler()
    {
        await using var server = await Start(Enhanced);

        var frames = await Exchange(server, Hl7Samples.Message(controlId: "E-2", accept: "AL", application: "NE"));

        Assert.Multiple(() =>
        {
            Assert.That(frames, Is.EqualTo(new[] { "CA" }));
            Assert.That(server.Handler.Received, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task Enhanced_ApplicationAckOnly_SendsNoCommitAck()
    {
        await using var server = await Start(Enhanced);

        var frames = await Exchange(server, Hl7Samples.Message(controlId: "E-3", accept: "NE", application: "AL"));

        Assert.That(frames, Is.EqualTo(new[] { "AA" }));
    }

    [Test]
    public async Task Enhanced_HandlerError_CommitsThenAnswersAe()
    {
        var handler = new RecordingHandler((_, _) => Task.FromResult(MllpHandlerResult.Error("bad data")));
        await using var server = await Start(Enhanced, handler);

        var frames = await Exchange(server, Hl7Samples.Message(controlId: "E-4", accept: "AL", application: "AL"), expectAtLeast: 2);

        Assert.That(frames, Is.EqualTo(new[] { "CA", "AE" }));
    }

    [Test]
    public async Task Enhanced_SuccessOnly_SendsNothingForAnError()
    {
        var handler = new RecordingHandler((_, _) => Task.FromResult(MllpHandlerResult.Error("bad data")));
        await using var server = await Start(Enhanced, handler);

        var frames = await Exchange(server, Hl7Samples.Message(controlId: "E-5", accept: "SU", application: "SU"));

        Assert.That(frames, Is.EqualTo(new[] { "CA" }), "the application ACK is suppressed because the outcome was an error");
    }

    [Test]
    public async Task Enhanced_ErrorOnly_SendsNothingForSuccess()
    {
        await using var server = await Start(Enhanced);

        var frames = await Exchange(server, Hl7Samples.Message(controlId: "E-6", accept: "ER", application: "ER"), expectAtLeast: 0);

        Assert.Multiple(() =>
        {
            Assert.That(frames, Is.Empty);
            Assert.That(server.Handler.Received, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task Enhanced_UnreadableMessage_AnswersCommitReject()
    {
        await using var server = await Start(Enhanced);

        var frames = await Exchange(server, Hl7Samples.Message(controlId: "E-7", charset: "KLINGON", accept: "AL", application: "AL"));

        Assert.Multiple(() =>
        {
            Assert.That(frames, Is.EqualTo(new[] { "CR" }));
            Assert.That(server.Handler.Received, Is.Empty);
        });
    }

    [Test]
    public async Task Enhanced_StoreDown_AnswersCommitRejectAndNeverCallsTheHandler()
    {
        var store = new FakeStore { Failure = new TimeoutException("db down") };
        await using var server = await Start(Enhanced, store: store);

        var frames = await Exchange(server, Hl7Samples.Message(controlId: "E-8", accept: "AL", application: "AL"));

        Assert.Multiple(() =>
        {
            Assert.That(frames, Is.EqualTo(new[] { "CR" }));
            Assert.That(server.Handler.Received, Is.Empty);
        });
    }

    [Test]
    public async Task Enhanced_Retry_GetsCommitAckAndTheOriginalApplicationCodeWithoutHandlingAgain()
    {
        var store = new FakeStore();
        await using var server = await Start(Enhanced, store: store);
        var message = Hl7Samples.Message(controlId: "E-9", accept: "AL", application: "AL");

        var first = await Exchange(server, message, expectAtLeast: 2);
        var retry = await Exchange(server, message, expectAtLeast: 2);

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.EqualTo(new[] { "CA", "AA" }));
            Assert.That(retry, Is.EqualTo(new[] { "CA", "AA" }));
            Assert.That(server.Handler.Received, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task Enhanced_CommitAndApplicationAcks_EchoTheControlIdAndSwapSenderAndReceiver()
    {
        await using var server = await Start(Enhanced);
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        await client.SendAsync(Hl7Samples.Message(controlId: "E-10", accept: "AL", application: "AL"));
        var commit = await client.ReadAckAsync();
        var application = await client.ReadAckAsync();

        Assert.Multiple(() =>
        {
            Assert.That(commit!.ControlId, Is.EqualTo("E-10"));
            Assert.That(application!.ControlId, Is.EqualTo("E-10"));
            Assert.That(commit.Text, Does.Contain("MSA|CA|E-10"));
        });
    }

    // ---- deferred application ACK -----------------------------------------------------------------------------------------------------------------------

    private sealed class DeferringHandler : IMllpMessageHandler
    {
        public TaskCompletionSource<IMllpDeferredAck?> Captured { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Calls;

        public Task<MllpHandlerResult> HandleAsync(MllpMessage message, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            Captured.TrySetResult(message.DeferredAck);
            return Task.FromResult(MllpHandlerResult.Defer());
        }
    }

    private static Task<ServerHarness> StartDeferring(DeferringHandler handler, Action<MllpFeedOptions>? feed = null) =>
        ServerHarness.StartAsync(ServerHarness.PlainResults(feed ?? Enhanced), new RecordingHandler((m, ct) => handler.HandleAsync(m, ct)));

    [Test]
    public async Task Deferred_ServerCommitsNowAndTheConnectionKeepsReadingWhileTheHandlerWorks()
    {
        var handler = new DeferringHandler();
        await using var server = await StartDeferring(handler);
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        await client.SendAsync(Hl7Samples.Message(controlId: "DF-1", accept: "AL", application: "AL"));
        var commit1 = await client.ReadAckAsync();
        await client.SendAsync(Hl7Samples.Message(controlId: "DF-2", accept: "AL", application: "AL"));
        var commit2 = await client.ReadAckAsync();

        Assert.Multiple(() =>
        {
            Assert.That(commit1!.Code, Is.EqualTo(AckCode.CA));
            Assert.That(commit1.ControlId, Is.EqualTo("DF-1"));
            Assert.That(commit2!.Code, Is.EqualTo(AckCode.CA));
            Assert.That(commit2.ControlId, Is.EqualTo("DF-2"), "the second message was read before the first one's application ACK");
        });
    }

    [Test]
    public async Task Deferred_CompletingLater_SendsTheApplicationAckOnTheSameConnection()
    {
        var handler = new DeferringHandler();
        await using var server = await StartDeferring(handler);
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());
        await client.SendAsync(Hl7Samples.Message(controlId: "DF-3", accept: "AL", application: "AL"));
        await client.ReadAckAsync(); // CA
        var deferred = (await handler.Captured.Task)!;

        var sent = await deferred.SendAsync(MllpHandlerResult.Error("downstream said no"), CancellationToken.None);
        var application = await client.ReadAckAsync();

        Assert.Multiple(() =>
        {
            Assert.That(sent, Is.True);
            Assert.That(application!.Code, Is.EqualTo(AckCode.AE));
            Assert.That(application.ControlId, Is.EqualTo("DF-3"));
        });
    }

    [Test]
    public async Task Deferred_SecondCall_HasNoEffect()
    {
        var handler = new DeferringHandler();
        await using var server = await StartDeferring(handler);
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());
        await client.SendAsync(Hl7Samples.Message(controlId: "DF-4", accept: "AL", application: "AL"));
        await client.ReadAckAsync();
        var deferred = (await handler.Captured.Task)!;

        var first = await deferred.SendAsync(MllpHandlerResult.Accept(), CancellationToken.None);
        var second = await deferred.SendAsync(MllpHandlerResult.Error("late"), CancellationToken.None);
        var frames = await ReadAllAsync(client);

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.True);
            Assert.That(second, Is.False);
            Assert.That(frames, Is.EqualTo(new[] { "AA" }));
        });
    }

    [Test]
    public async Task Deferred_ConnectionClosedBeforeCompletion_ReturnsFalse()
    {
        var handler = new DeferringHandler();
        await using var server = await StartDeferring(handler);
        IMllpDeferredAck deferred;
        await using (var client = await RawMllpClient.ConnectAsync(server.PortOf()))
        {
            await client.SendAsync(Hl7Samples.Message(controlId: "DF-5", accept: "AL", application: "AL"));
            await client.ReadAckAsync();
            deferred = (await handler.Captured.Task)!;
        }

        await Task.Delay(300);
        var sent = await deferred.SendAsync(MllpHandlerResult.Accept(), CancellationToken.None);

        Assert.That(sent, Is.False);
    }

    [Test]
    public async Task Deferred_ApplicationAckSuppressedByMsh16_ReturnsTrueAndSendsNothing()
    {
        var handler = new DeferringHandler();
        await using var server = await StartDeferring(handler);
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());
        await client.SendAsync(Hl7Samples.Message(controlId: "DF-6", accept: "AL", application: "ER"));
        await client.ReadAckAsync();
        var deferred = (await handler.Captured.Task)!;

        var sent = await deferred.SendAsync(MllpHandlerResult.Accept(), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(sent, Is.True);
            Assert.That(client.TryReadPayloadAsync(s_quiet).Result, Is.Null);
        });
    }

    [Test]
    public async Task Deferred_AfterItCompletes_ARetryGetsTheRememberedCodeWithoutHandlingAgain()
    {
        var handler = new DeferringHandler();
        await using var server = await StartDeferring(handler);
        var message = Hl7Samples.Message(controlId: "DF-7", accept: "AL", application: "AL");
        await using (var client = await RawMllpClient.ConnectAsync(server.PortOf()))
        {
            await client.SendAsync(message);
            await client.ReadAckAsync();
            await (await handler.Captured.Task)!.SendAsync(MllpHandlerResult.Accept(), CancellationToken.None);
            await client.ReadAckAsync();
        }

        var retry = await Exchange(server, message, expectAtLeast: 2);

        Assert.Multiple(() =>
        {
            Assert.That(retry, Is.EqualTo(new[] { "CA", "AA" }));
            Assert.That(handler.Calls, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task Deferred_OnAnOriginalModeFeed_IsRefusedWithAe()
    {
        var handler = new DeferringHandler();
        await using var server = await StartDeferring(handler, feed: _ => { });

        var frames = await Exchange(server, Hl7Samples.Message(controlId: "DF-8", accept: "AL", application: "AL"));

        Assert.Multiple(() =>
        {
            Assert.That(frames, Is.EqualTo(new[] { "AE" }));
            Assert.That(handler.Captured.Task.Result, Is.Null, "no deferred sender is offered without enhanced mode");
        });
    }

    [Test]
    public async Task Deferred_SendingADeferredResult_Throws()
    {
        var handler = new DeferringHandler();
        await using var server = await StartDeferring(handler);
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());
        await client.SendAsync(Hl7Samples.Message(controlId: "DF-9", accept: "AL", application: "AL"));
        await client.ReadAckAsync();
        var deferred = (await handler.Captured.Task)!;

        Assert.ThrowsAsync<ArgumentException>(async () => await deferred.SendAsync(MllpHandlerResult.Defer(), CancellationToken.None));
    }

    [Test]
    public async Task Deferred_HandlerCompletesThroughTheSenderBeforeReturningAResult_SendsOnlyOneApplicationAck()
    {
        var handler = new RecordingHandler(async (m, _) =>
        {
            await m.DeferredAck!.SendAsync(MllpHandlerResult.Error("sent early"), CancellationToken.None);
            return MllpHandlerResult.Accept();
        });
        await using var server = await Start(Enhanced, handler);

        var frames = await Exchange(server, Hl7Samples.Message(controlId: "DF-10", accept: "AL", application: "AL"), expectAtLeast: 2);

        Assert.That(frames, Is.EqualTo(new[] { "CA", "AE" }));
    }

    // ---- MLLP Release 2 ---------------------------------------------------------------------------------------------------------------------------------

    [Test]
    public async Task Release2Off_NoTransportAckIsSent()
    {
        await using var server = await Start();

        var frames = await Exchange(server, Hl7Samples.Message(controlId: "R-1"));

        Assert.That(frames, Is.EqualTo(new[] { "AA" }));
    }

    [Test]
    public async Task Release2On_SendsATransportAckThenTheHl7Ack()
    {
        await using var server = await Start(Release2);

        var frames = await Exchange(server, Hl7Samples.Message(controlId: "R-2"), expectAtLeast: 2);

        Assert.That(frames, Is.EqualTo(new[] { "ACK", "AA" }));
    }

    [Test]
    public async Task Release2On_TransportAckIsAFrameOfTheSingleByte0x06()
    {
        await using var server = await Start(Release2);
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        await client.SendAsync(Hl7Samples.Message(controlId: "R-3"));
        var frame = await client.TryReadPayloadAsync();

        Assert.That(frame, Is.EqualTo(new byte[] { 0x06 }));
    }

    [Test]
    public async Task Release2On_StoreDown_AnswersNakAndNothingElse()
    {
        var store = new FakeStore { Failure = new TimeoutException("db down") };
        await using var server = await Start(Release2, store: store);

        var frames = await Exchange(server, Hl7Samples.Message(controlId: "R-4"));

        Assert.Multiple(() =>
        {
            Assert.That(frames, Is.EqualTo(new[] { "NAK" }));
            Assert.That(server.Handler.Received, Is.Empty);
        });
    }

    [Test]
    public async Task Release2On_WithEnhanced_SendsTransportAckThenCommitAckThenApplicationAck()
    {
        await using var server = await Start(f => { Release2(f); Enhanced(f); });

        var frames = await Exchange(server, Hl7Samples.Message(controlId: "R-5", accept: "AL", application: "AL"), expectAtLeast: 3);

        Assert.That(frames, Is.EqualTo(new[] { "ACK", "CA", "AA" }));
    }

    [Test]
    public async Task Release2On_Retry_GetsTheTransportAckAgainAndIsNotHandledAgain()
    {
        await using var server = await Start(Release2);
        var message = Hl7Samples.Message(controlId: "R-6");

        await Exchange(server, message, expectAtLeast: 2);
        var retry = await Exchange(server, message, expectAtLeast: 2);

        Assert.Multiple(() =>
        {
            Assert.That(retry, Is.EqualTo(new[] { "ACK", "AA" }));
            Assert.That(server.Handler.Received, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task Release2On_AStrayTransportAckFromThePeer_IsIgnoredAndTheConnectionStaysUsable()
    {
        await using var server = await Start(Release2);
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        await client.SendRawBytesAsync(Wire.Frame([0x06]));
        await client.SendAsync(Hl7Samples.Message(controlId: "R-7"));
        var frames = await ReadAllAsync(client, expectAtLeast: 2);

        Assert.That(frames, Is.EqualTo(new[] { "ACK", "AA" }));
    }
}
