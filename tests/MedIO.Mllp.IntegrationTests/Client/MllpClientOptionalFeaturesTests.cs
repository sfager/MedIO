using Microsoft.Extensions.DependencyInjection;
using MedIO.Mllp.Acks;
using MedIO.Mllp.Client;
using MedIO.Mllp.Configuration;
using MedIO.Mllp.IntegrationTests.Support;
using MedIO.Mllp.Server;

namespace MedIO.Mllp.IntegrationTests.Client;

/// <summary>The client's enhanced acknowledgement mode and MLLP Release 2, each on and off.</summary>
[TestFixture]
public class MllpClientOptionalFeaturesTests
{
    private static void Enhanced(MllpFeedOptions f) => f.AckMode = MllpAckMode.Enhanced;

    private static void Release2(MllpFeedOptions f) => f.MllpRelease2 = true;

    private static void Both(MllpFeedOptions f)
    {
        Enhanced(f);
        Release2(f);
    }

    private static Task<ServerHarness> StartServer(Action<MllpFeedOptions>? feed = null, RecordingHandler? handler = null) =>
        ServerHarness.StartAsync(ServerHarness.PlainResults(feed), handler);

    private static ClientHarness ClientTo(int port, Action<MllpFeedOptions>? feed = null, Action<MllpOptions>? root = null) =>
        ClientHarness.Create(ClientHarness.PlainTo(port, feed, root));

    // ---- default path unchanged -------------------------------------------------------------------------------------------------------------------------

    [Test]
    public async Task Default_OriginalClient_OneAckAndNoCommitCode()
    {
        await using var server = await StartServer();
        await using var clients = ClientTo(server.PortOf());

        var result = await clients.Client().SendAsync(Hl7Samples.Message(controlId: "C-1", accept: "AL", application: "AL"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Code, Is.EqualTo(AckCode.AA));
            Assert.That(result.CommitCode, Is.Null);
        });
    }

    [Test]
    public async Task Enhanced_MessageAsksForNothing_IsOriginalMode()
    {
        await using var server = await StartServer(Enhanced);
        await using var clients = ClientTo(server.PortOf(), Enhanced);

        var result = await clients.Client().SendAsync(Hl7Samples.Message(controlId: "C-2"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Code, Is.EqualTo(AckCode.AA));
            Assert.That(result.CommitCode, Is.Null);
        });
    }

    // ---- enhanced mode ----------------------------------------------------------------------------------------------------------------------------------

    [Test]
    public async Task Enhanced_AlAl_WaitsForBothAcksAndReturnsTheApplicationAckWithTheCommitCode()
    {
        await using var server = await StartServer(Enhanced);
        await using var clients = ClientTo(server.PortOf(), Enhanced);

        var result = await clients.Client().SendAsync(Hl7Samples.Message(controlId: "C-3", accept: "AL", application: "AL"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Code, Is.EqualTo(AckCode.AA));
            Assert.That(result.CommitCode, Is.EqualTo(AckCode.CA));
            Assert.That(result.RawAck, Does.Contain("MSA|AA|C-3"));
            Assert.That(result.Attempts, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task Enhanced_CommitOnly_ReturnsTheCommitAck()
    {
        await using var server = await StartServer(Enhanced);
        await using var clients = ClientTo(server.PortOf(), Enhanced);

        var result = await clients.Client().SendAsync(Hl7Samples.Message(controlId: "C-4", accept: "AL", application: "NE"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Code, Is.EqualTo(AckCode.CA));
            Assert.That(result.CommitCode, Is.EqualTo(AckCode.CA));
        });
    }

    [Test]
    public async Task Enhanced_ApplicationOnly_ReturnsTheApplicationAck()
    {
        await using var server = await StartServer(Enhanced);
        await using var clients = ClientTo(server.PortOf(), Enhanced);

        var result = await clients.Client().SendAsync(Hl7Samples.Message(controlId: "C-5", accept: "NE", application: "AL"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Code, Is.EqualTo(AckCode.AA));
            Assert.That(result.CommitCode, Is.Null);
        });
    }

    [Test]
    public async Task Enhanced_ApplicationError_IsReturnedAsAeAfterTheCommitAndNotRetried()
    {
        var handler = new RecordingHandler((_, _) => Task.FromResult(MllpHandlerResult.Error("bad data")));
        await using var server = await StartServer(Enhanced, handler);
        await using var clients = ClientTo(server.PortOf(), Enhanced);

        var result = await clients.Client().SendAsync(Hl7Samples.Message(controlId: "C-6", accept: "AL", application: "AL"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Code, Is.EqualTo(AckCode.AE));
            Assert.That(result.CommitCode, Is.EqualTo(AckCode.CA));
            Assert.That(result.Attempts, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task Enhanced_CommitRejectFromTheServer_IsRetriedUntilTheStoreRecovers()
    {
        var store = new FakeStore { Failure = new TimeoutException("db down") };
        await using var server = await ServerHarness.StartAsync(
            ServerHarness.PlainResults(f => { Enhanced(f); f.Store = "Fake"; }),
            extend: (services, builder) =>
            {
                services.AddSingleton(store);
                builder.AddMllpMessageStore<FakeStore>("Fake");
            });
        await using var clients = ClientTo(server.PortOf(), Enhanced);
        var send = clients.Client().SendAsync(Hl7Samples.Message(controlId: "C-7", accept: "AL", application: "AL"), CancellationToken.None).AsTask();

        await Task.Delay(30);
        store.Failure = null;
        var result = await send;

        Assert.Multiple(() =>
        {
            Assert.That(result.Code, Is.EqualTo(AckCode.AA));
            Assert.That(result.Attempts, Is.GreaterThan(1));
            Assert.That(server.Handler.Received, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task Enhanced_DeferredApplicationAck_ClientWaitsForTheLateAck()
    {
        var handler = new RecordingHandler((m, token) =>
        {
            _ = Task.Run(
                async () =>
                {
                    await Task.Delay(300);
                    await m.DeferredAck!.SendAsync(MllpHandlerResult.Accept(), CancellationToken.None);
                },
                token);
            return Task.FromResult(MllpHandlerResult.Defer());
        });
        await using var server = await StartServer(Enhanced, handler);
        await using var clients = ClientTo(server.PortOf(), Enhanced);

        var result = await clients.Client().SendAsync(Hl7Samples.Message(controlId: "C-8", accept: "AL", application: "AL"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Code, Is.EqualTo(AckCode.AA));
            Assert.That(result.CommitCode, Is.EqualTo(AckCode.CA));
            Assert.That(result.RoundTrip, Is.GreaterThan(TimeSpan.FromMilliseconds(250)));
        });
    }

    [TestCase("SU", "AL")]
    [TestCase("AL", "ER")]
    [TestCase("XX", "AL")]
    public async Task Enhanced_ConditionalValues_AreRefusedBeforeSending(string accept, string application)
    {
        await using var server = await StartServer(Enhanced);
        await using var clients = ClientTo(server.PortOf(), Enhanced);

        Assert.ThrowsAsync<ArgumentException>(async () =>
            await clients.Client().SendAsync(Hl7Samples.Message(controlId: "C-9", accept: accept, application: application), CancellationToken.None));
        Assert.That(server.Handler.Received, Is.Empty);
    }

    [Test]
    public async Task Enhanced_BothNever_IsRefusedBecauseThereIsNothingToWaitFor()
    {
        await using var server = await StartServer(Enhanced);
        await using var clients = ClientTo(server.PortOf(), Enhanced);

        Assert.ThrowsAsync<ArgumentException>(async () =>
            await clients.Client().SendAsync(Hl7Samples.Message(controlId: "C-10", accept: "NE", application: "NE"), CancellationToken.None));
    }

    // ---- MLLP Release 2 ---------------------------------------------------------------------------------------------------------------------------------

    [Test]
    public async Task Release2_BothSides_DeliversAndReturnsTheHl7Ack()
    {
        await using var server = await StartServer(Release2);
        await using var clients = ClientTo(server.PortOf(), Release2);

        var result = await clients.Client().SendAsync(Hl7Samples.Message(controlId: "R-1"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Code, Is.EqualTo(AckCode.AA));
            Assert.That(result.Attempts, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task Release2_WithEnhanced_ReadsAllThreeAcks()
    {
        await using var server = await StartServer(Both);
        await using var clients = ClientTo(server.PortOf(), Both);

        var result = await clients.Client().SendAsync(Hl7Samples.Message(controlId: "R-2", accept: "AL", application: "AL"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Code, Is.EqualTo(AckCode.AA));
            Assert.That(result.CommitCode, Is.EqualTo(AckCode.CA));
        });
    }

    [Test]
    public async Task Release2_ServerAnswersNak_IsRetriedThenFailsAfterTheRetries()
    {
        await using var fake = new FakeAckServer(_ => [0x15]);
        await using var clients = ClientTo(fake.Port, Release2, o => { });

        var ex = Assert.ThrowsAsync<MllpSendException>(async () =>
            await clients.Client().SendAsync(Hl7Samples.Message(controlId: "R-3"), CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(ex!.Message, Does.Contain("NAK"));
            Assert.That(fake.Received.Count, Is.EqualTo(ex.Attempts));
            Assert.That(ex.Attempts, Is.GreaterThan(1));
        });
    }

    [Test]
    public async Task Release2_PartnerWithoutRelease2_ReplyIsTakenAsTheHl7Ack()
    {
        await using var server = await StartServer();
        await using var clients = ClientTo(server.PortOf(), Release2);

        var result = await clients.Client().SendAsync(Hl7Samples.Message(controlId: "R-4"), CancellationToken.None);

        Assert.That(result.Code, Is.EqualTo(AckCode.AA));
    }

    [Test]
    public async Task Release2_RealServerWithStoreDown_NakIsRetriedUntilItRecovers()
    {
        var store = new FakeStore { Failure = new TimeoutException("db down") };
        await using var server = await ServerHarness.StartAsync(
            ServerHarness.PlainResults(f => { Release2(f); f.Store = "Fake"; }),
            extend: (services, builder) =>
            {
                services.AddSingleton(store);
                builder.AddMllpMessageStore<FakeStore>("Fake");
            });
        await using var clients = ClientTo(server.PortOf(), Release2);
        var send = clients.Client().SendAsync(Hl7Samples.Message(controlId: "R-5"), CancellationToken.None).AsTask();

        await Task.Delay(30);
        store.Failure = null;
        var result = await send;

        Assert.Multiple(() =>
        {
            Assert.That(result.Code, Is.EqualTo(AckCode.AA));
            Assert.That(server.Handler.Received, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task Release2_GarbageSingleByteReply_IsAProtocolError()
    {
        await using var fake = new FakeAckServer(_ => [0x41]);
        await using var clients = ClientTo(fake.Port, Release2);

        Assert.ThrowsAsync<MllpProtocolException>(async () =>
            await clients.Client().SendAsync(Hl7Samples.Message(controlId: "R-6"), CancellationToken.None));
    }
}
