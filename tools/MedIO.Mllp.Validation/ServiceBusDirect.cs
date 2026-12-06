using System.Diagnostics;
using Azure.Identity;
using Azure.Messaging.ServiceBus;

namespace MedIO.Mllp.Validation;

/// <summary>
/// Offers a fixed message rate straight to the queue with many sends in flight, shaped like the store's traffic (a session per
/// partition key, a message id for duplicate detection). Isolates Service Bus throttling from the MLLP path's one-in-flight-per-connection limit.
/// </summary>
internal static class ServiceBusDirect
{
    public static async Task<int> RunAsync(string ns, string queue, int rate, int seconds)
    {
        await using var client = new ServiceBusClient(ns, new AzureCliCredential());
        await using var sender = client.CreateSender(queue);
        var runId = DateTime.UtcNow.ToString("HHmmss");
        var payload = new byte[600]; // about the size of a small HL7 message
        var total = rate * seconds;
        var ok = 0;
        var busy = 0;
        var other = 0;
        var latencies = new List<double>(total);
        var gate = new object();
        var tasks = new List<Task>(total);
        var started = Stopwatch.GetTimestamp();
        for (var n = 0; n < total; n++)
        {
            var due = started + (long)(n / (double)rate * Stopwatch.Frequency);
            var wait = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), due);
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait);
            }

            var i = n;
            tasks.Add(Task.Run(async () =>
            {
                var message = new ServiceBusMessage(payload) { MessageId = $"DIRECT-{runId}-{i}", SessionId = $"PAT-{i % 50:D4}" };
                var t0 = Stopwatch.GetTimestamp();
                try
                {
                    await sender.SendMessageAsync(message);
                    lock (gate)
                    {
                        ok++;
                        latencies.Add(Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
                    }
                }
                catch (ServiceBusException ex) when (ex.Reason == ServiceBusFailureReason.ServiceBusy)
                {
                    lock (gate) { busy++; }
                }
                catch (Exception)
                {
                    lock (gate) { other++; }
                }
            }));
        }

        await Task.WhenAll(tasks);
        var elapsed = Stopwatch.GetElapsedTime(started);
        var sorted = latencies.OrderBy(x => x).ToArray();
        double Pct(double q) => sorted.Length == 0 ? double.NaN : sorted[Math.Min(sorted.Length - 1, (int)Math.Ceiling(q * sorted.Length) - 1)];
        Console.WriteLine($"offered {total} in {elapsed.TotalSeconds:F1}s = {total / elapsed.TotalSeconds:F0} msg/s; sent {ok}, throttled (ServerBusy) {busy}, other failures {other}");
        Console.WriteLine($"send latency ms: p50 {Pct(.5):F1}  p95 {Pct(.95):F1}  p99 {Pct(.99):F1}");
        return busy == 0 && other == 0 ? 0 : 1;
    }
}
