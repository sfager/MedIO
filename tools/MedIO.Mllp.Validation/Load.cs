using System.Diagnostics;
using MedIO.Mllp.Acks;
using MedIO.Mllp.Client;
using MedIO.Mllp.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MedIO.Mllp.Validation;

/// <summary>
/// Open-loop load: <c>partners</c> senders each offer <c>rate</c> messages per second to the replica ports (partner i uses
/// replica i mod N, as a load balancer would pin it). Latency is the client's first-byte-to-ACK round trip, which is the
/// design's "HL7 ACK round trip". Sends are scheduled on a fixed clock and never wait for earlier ones, so a slow ACK shows up
/// as latency rather than as a lower offered rate.
/// </summary>
internal static class Load
{
    public static int Retries { get; set; }

    private static readonly string RunId = DateTime.UtcNow.ToString("HHmmss");

    public static async Task<int> RunAsync(int[] ports, int partners, int rate, TimeSpan duration, double targetMs)
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddSimpleConsole().SetMinimumLevel(LogLevel.Error));
        services.AddMllp(options =>
        {
            for (var p = 0; p < partners; p++)
            {
                options.Partners[$"P{p}"] = new MllpPartnerOptions
                {
                    Endpoint = $"127.0.0.1:{ports[p % ports.Length]}",
                    Transport = MllpTransport.PlainTcp,
                    AllowPlainTcp = true,
                    SendingApplication = $"LOADAPP{p}",
                    Feeds = { ["Results"] = new MllpFeedOptions { Preset = "Results", Connections = 3, AckTimeout = TimeSpan.FromSeconds(5), MaxRetries = Retries } },
                };
            }
        }).AddMllpClient();
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IMllpClientFactory>();

        // Warm up connections so the run does not measure TCP setup.
        for (var p = 0; p < partners; p++)
        {
            for (var i = 0; i < 8; i++)
            {
                await factory.Get($"P{p}", "Results").SendAsync(Message($"WARM-{RunId}-{p}-{i}"), CancellationToken.None);
            }
        }

        var latencies = new List<double>[partners];
        var failures = new int[partners];
        var sent = new int[partners];
        var started = Stopwatch.GetTimestamp();
        var tasks = Enumerable.Range(0, partners).Select(p => Task.Run(async () =>
        {
            latencies[p] = new List<double>(rate * (int)duration.TotalSeconds);
            var inflight = new List<Task>();
            var interval = TimeSpan.FromSeconds(1.0 / rate);
            var total = (int)(rate * duration.TotalSeconds);
            var client = factory.Get($"P{p}", "Results");
            var gate = new object();
            for (var n = 0; n < total; n++)
            {
                var due = started + (long)(n * interval.TotalSeconds * Stopwatch.Frequency);
                var wait = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), due);
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait);
                }

                var id = $"LOAD-{RunId}-{p}-{n}";
                var scheduled = due;
                sent[p]++;
                inflight.Add(Task.Run(async () =>
                {
                    try
                    {
                        var ack = await client.SendAsync(Message(id), CancellationToken.None);
                        var ms = Stopwatch.GetElapsedTime(scheduled).TotalMilliseconds; // includes any queueing in the client
                        lock (gate)
                        {
                            if (ack.Code == AckCode.AA)
                            {
                                latencies[p].Add(ack.RoundTrip.TotalMilliseconds);
                            }
                            else
                            {
                                failures[p]++;
                            }
                        }

                        _ = ms;
                    }
                    catch
                    {
                        lock (gate)
                        {
                            failures[p]++;
                        }
                    }
                }));
                if (inflight.Count > 2000)
                {
                    inflight.RemoveAll(t => t.IsCompleted);
                }
            }

            await Task.WhenAll(inflight);
        })).ToArray();
        await Task.WhenAll(tasks);
        var elapsed = Stopwatch.GetElapsedTime(started);

        var all = latencies.SelectMany(l => l).OrderBy(x => x).ToArray();
        var failed = failures.Sum();
        var offered = sent.Sum();
        Console.WriteLine($"offered {offered} msgs in {elapsed.TotalSeconds:F1}s = {offered / elapsed.TotalSeconds:F0} msg/s, acked AA {all.Length}, failed {failed}");
        Console.WriteLine($"ACK round trip ms: p50 {Pct(all, .50):F2}  p95 {Pct(all, .95):F2}  p99 {Pct(all, .99):F2}  max {all.LastOrDefault():F2}");
        for (var p = 0; p < partners; p++)
        {
            var l = latencies[p].OrderBy(x => x).ToArray();
            Console.WriteLine($"  P{p} -> replica {p % ports.Length}: p95 {Pct(l, .95):F2} ms, failed {failures[p]}");
        }

        var ok = failed == 0 && Pct(all, .95) <= targetMs;
        Console.WriteLine(ok ? $"PASS: p95 within {targetMs} ms, no failures" : $"FAIL: target p95 <= {targetMs} ms with no failures");
        return ok ? 0 : 1;
    }

    private static double Pct(double[] sorted, double q) => sorted.Length == 0 ? double.NaN : sorted[Math.Min(sorted.Length - 1, (int)Math.Ceiling(q * sorted.Length) - 1)];

    private static string Message(string id) =>
        $@"MSH|^~\&|LOADAPP|LOADFAC|MEDIO|HOSP|20260101120000||ORU^R01^ORU_R01|{id}|P|2.5.1" + "\r"
        + "PID|1||PAT-0001^^^HOSP^MR||TESTPATIENT^SYNTHETIC\r"
        + "OBR|1|ORD-1||LAB^PANEL\r"
        + "OBX|1|ST|GLU^Glucose||5.4|mmol/L|||||F\r";
}
