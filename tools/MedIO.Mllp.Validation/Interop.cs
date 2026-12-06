using System.Collections.Concurrent;
using MedIO.Mllp.Acks;
using MedIO.Mllp.Client;
using MedIO.Mllp.Configuration;
using MedIO.Mllp.Encodings;
using MedIO.Mllp.Server;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MedIO.Mllp.Validation;

/// <summary>
/// Sends every preset message type in all four encodings through Mirth Connect and back into our server:
/// our client, then Mirth's TCP listener, then Mirth's TCP sender, then our server, with the ACK returning the same way.
/// That exercises Mirth's MLLP framing against both of our roles. Bytes must arrive exactly as sent.
/// </summary>
internal static class Interop
{
    private const int FirstMirthPort = 6661;
    private const int FirstServerPort = 2601;

    private static readonly MessageEncoding[] s_encodings = [MessageEncoding.Utf8, MessageEncoding.Ascii, MessageEncoding.Iso88591, MessageEncoding.Windows1252];

    public static async Task<int> RunAsync(string mirthApi, string mirthHostFromContainer)
    {
        using var mirth = new Mirth(mirthApi, "admin", "admin");
        await mirth.RemoveAllChannelsAsync();
        for (var i = 0; i < s_encodings.Length; i++)
        {
            await mirth.DeployRelayAsync($"relay-{s_encodings[i]}", FirstMirthPort + i, mirthHostFromContainer, FirstServerPort + i, s_encodings[i]);
        }

        var received = new ConcurrentDictionary<string, string>();
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddSimpleConsole().SetMinimumLevel(LogLevel.Warning));
        services.AddSingleton<IMllpMessageHandler>(new CaptureHandler(received));
        services.AddMllp(options =>
        {
            options.RetryBaseDelay = TimeSpan.FromMilliseconds(100);
            for (var i = 0; i < s_encodings.Length; i++)
            {
                var e = s_encodings[i];
                var server = new MllpPartnerOptions { Listen = $"0.0.0.0:{FirstServerPort + i}", Transport = MllpTransport.PlainTcp, AllowPlainTcp = true };
                var client = new MllpPartnerOptions { Endpoint = $"127.0.0.1:{FirstMirthPort + i}", Transport = MllpTransport.PlainTcp, AllowPlainTcp = true };
                foreach (var sample in Samples.All)
                {
                    server.Feeds[sample.Preset] = new MllpFeedOptions { Preset = sample.Preset, Encoding = e };
                    client.Feeds[sample.Preset] = new MllpFeedOptions { Preset = sample.Preset, Encoding = e, AckTimeout = TimeSpan.FromSeconds(10) };
                }

                options.Partners[$"S-{e}"] = server;
                options.Partners[$"C-{e}"] = client;
            }
        }).AddMllpServer().AddMllpClient();

        await using var provider = services.BuildServiceProvider();
        var serverHost = provider.GetRequiredService<MllpServer>();
        await serverHost.StartAsync(CancellationToken.None);
        await Task.Delay(1500); // let Mirth start its listeners

        var factory = provider.GetRequiredService<IMllpClientFactory>();
        var failures = 0;
        var total = 0;
        foreach (var e in s_encodings)
        {
            foreach (var sample in Samples.All)
            {
                total++;
                var controlId = $"INTEROP-{e}-{sample.Preset}";
                var text = Samples.Build(sample, e, controlId);
                string verdict;
                try
                {
                    var ack = await factory.Get($"C-{e}", sample.Preset).SendAsync(text, CancellationToken.None);
                    var same = received.TryGetValue(controlId, out var got) && got == text;
                    verdict = ack.Code == AckCode.AA && same ? "ok" : $"FAIL (ack {ack.Code}, bytes identical: {same})";
                }
                catch (Exception ex)
                {
                    verdict = $"FAIL ({ex.GetType().Name}: {ex.Message})";
                }

                if (verdict != "ok")
                {
                    failures++;
                }

                Console.WriteLine($"{e,-12} {sample.MessageType,-18} {verdict}");
            }
        }

        await serverHost.StopAsync(CancellationToken.None);
        Console.WriteLine($"\n{total - failures}/{total} passed");
        return failures == 0 ? 0 : 1;
    }

    private sealed class CaptureHandler(ConcurrentDictionary<string, string> received) : IMllpMessageHandler
    {
        public Task<MllpHandlerResult> HandleAsync(MllpMessage message, CancellationToken ct)
        {
            received[message.Header.ControlId] = message.Text;
            return Task.FromResult(MllpHandlerResult.Accept());
        }
    }
}
