using MedIO.Mllp.Acks;
using MedIO.Mllp.Configuration;
using MedIO.Mllp.IntegrationTests.Support;
using MedIO.Mllp.Parsers.NHapi;
using MedIO.Mllp.Server;
using NHapi.Base.Model;

namespace MedIO.Mllp.IntegrationTests.Server;

[TestFixture]
public class MllpServerNHapiTests
{
    private const string Adt =
        "MSH|^~\\&|LABAPP|LABFAC|MEDIO|HOSP|20260101120000||ADT^A01^ADT_A01|@ID@|P|2.5.1\r"
        + "EVN|A01|20260101120000\r"
        + "PID|1||PAT-SECRET-0001^^^HOSP^MR||TESTPATIENT^SYNTHETIC\r"
        + "PV1|1|I|WARD^1^1\r";

    private static Task<ServerHarness> Start(string? parser, RecordingHandler? handler = null) =>
        ServerHarness.StartAsync(
            ServerHarness.PlainResults(f =>
            {
                f.Preset = "Adt";
                if (parser is not null)
                {
                    f.Parser = parser;
                }
            }),
            handler,
            extend: (_, builder) => builder.AddMllpNHapiParser());

    private static async Task<ReceivedAck?> Send(ServerHarness server, string message)
    {
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());
        await client.SendAsync(message);
        return await client.ReadAckAsync();
    }

    [Test]
    public async Task NHapiFeed_HandlerReceivesAnNHapiModel()
    {
        await using var server = await Start("NHapi");

        var ack = await Send(server, Adt.Replace("@ID@", "N-1", StringComparison.Ordinal));

        var message = server.Handler.Received.Single();
        Assert.Multiple(() =>
        {
            Assert.That(ack!.Code, Is.EqualTo(AckCode.AA));
            Assert.That(message.Parsed, Is.InstanceOf<NHapi.Model.V251.Message.ADT_A01>());
            Assert.That(((IMessage)message.Parsed!).GetStructureName(), Is.EqualTo("ADT_A01"));
            Assert.That(message.Header.ControlId, Is.EqualTo("N-1"));
        });
    }

    [Test]
    public async Task DefaultFeed_HandlerStillGetsNoModel()
    {
        await using var server = await Start(parser: null);

        await Send(server, Adt.Replace("@ID@", "N-2", StringComparison.Ordinal));

        Assert.That(server.Handler.Received.Single().Parsed, Is.Null);
    }

    [Test]
    public async Task NHapiFeed_MessageNHapiCannotParse_AnswersAeAndNeverLogsContent()
    {
        await using var server = await Start("NHapi");
        var bad = "MSH|^~\\&|LABAPP|LABFAC|MEDIO|HOSP|20260101||ADT^A01^ADT_A01|N-3|P|9.9\rPID|1||PAT-SECRET-0001\r";

        var ack = await Send(server, bad);

        Assert.Multiple(() =>
        {
            Assert.That(ack!.Code, Is.EqualTo(AckCode.AE));
            Assert.That(server.Handler.Received, Is.Empty);
            Assert.That(string.Join("\n", server.Logs.Lines), Does.Not.Contain("PAT-SECRET-0001"));
        });
    }

    [Test]
    public async Task NHapiFeed_ModelIsAvailableToEnhancedDeferredWork()
    {
        var handler = new RecordingHandler((m, _) => Task.FromResult(m.Parsed is IMessage ? MllpHandlerResult.Accept() : MllpHandlerResult.Error("no model")));
        await using var server = await Start("NHapi", handler);

        var ack = await Send(server, Adt.Replace("@ID@", "N-4", StringComparison.Ordinal));

        Assert.That(ack!.Code, Is.EqualTo(AckCode.AA));
    }
}
