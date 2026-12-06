using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using MedIO.Mllp.Client;
using MedIO.Mllp.Configuration;
using MedIO.Mllp.Diagnostics;
using MedIO.Mllp.Framing;
using MedIO.Mllp.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MedIO.Mllp.IntegrationTests.Support;

/// <summary>Builds an <see cref="IMllpClientFactory"/> from options, with quick retry delays.</summary>
internal sealed class ClientHarness : IAsyncDisposable
{
    private readonly ServiceProvider _provider;

    private ClientHarness(ServiceProvider provider, LogSink logs)
    {
        _provider = provider;
        Logs = logs;
        Factory = provider.GetRequiredService<IMllpClientFactory>();
    }

    public LogSink Logs { get; }

    public IMllpClientFactory Factory { get; }

    public IMllpClient Client(string partner = "P", string feed = "Results") => Factory.Get(partner, feed);

    /// <summary>Options for partner "P", feed "Results", plain TCP to <paramref name="port"/> on loopback.</summary>
    public static Action<MllpOptions> PlainTo(int port, Action<MllpFeedOptions>? feed = null, Action<MllpOptions>? root = null) =>
        options =>
        {
            var results = new MllpFeedOptions { Preset = "Results" };
            feed?.Invoke(results);
            options.Partners["P"] = new MllpPartnerOptions
            {
                Endpoint = $"127.0.0.1:{port}",
                Transport = MllpTransport.PlainTcp,
                AllowPlainTcp = true,
                Feeds = { ["Results"] = results },
            };
            options.RetryBaseDelay = TimeSpan.FromMilliseconds(10);
            options.RetryMaxDelay = TimeSpan.FromMilliseconds(50);
            root?.Invoke(options);
        };

    public static ClientHarness Create(
        Action<MllpOptions> configure,
        IMllpCertificateProvider? certificates = null,
        IMllpCertificateValidator? validator = null)
    {
        var logs = new LogSink();
        var services = new ServiceCollection();
        services.AddSingleton(logs);
        services.AddSingleton(typeof(ILogger<>), typeof(SinkLogger<>));
        if (certificates is not null)
        {
            services.AddSingleton(certificates);
        }

        if (validator is not null)
        {
            services.AddSingleton(validator);
        }

        services.AddMllp(configure).AddMllpClient();
        return new ClientHarness(services.BuildServiceProvider(), logs);
    }

    public ValueTask DisposeAsync() => _provider.DisposeAsync();
}

/// <summary>Counts the library's metrics while it is alive.</summary>
internal sealed class MetricsCollector : IDisposable
{
    private readonly MeterListener _listener = new();
    private readonly ConcurrentDictionary<string, long> _values = new();

    public MetricsCollector()
    {
        _listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == MllpTelemetry.Name)
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Add(instrument.Name, tags, value));
        _listener.SetMeasurementEventCallback<double>((instrument, _, tags, _) => Add(instrument.Name + "|count", tags, 1));
        _listener.Start();
    }

    /// <summary>The sum for an instrument and exactly the given <c>key=value</c> tags (any order). Histograms use the name plus <c>|count</c>.</summary>
    public long Get(string instrument, params string[] tags) =>
        _values.GetValueOrDefault(instrument + string.Concat(tags.OrderBy(t => t, StringComparer.Ordinal).Select(t => "|" + t)));

    public void Dispose() => _listener.Dispose();

    private void Add(string name, ReadOnlySpan<KeyValuePair<string, object?>> tags, long value)
    {
        var key = name + string.Concat(tags.ToArray().Select(t => $"{t.Key}={t.Value}").OrderBy(t => t, StringComparer.Ordinal).Select(t => "|" + t));
        _values.AddOrUpdate(key, value, (_, old) => old + value);
    }
}

/// <summary>A server that answers each frame with whatever the test says, for protocol-error cases.</summary>
internal sealed class FakeAckServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;
    private readonly Func<string, byte[]?> _reply;

    public FakeAckServer(Func<string, byte[]?> reply)
    {
        _reply = reply;
        _listener.Start();
        _loop = Task.Run(AcceptAsync);
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public ConcurrentQueue<string> Received { get; } = new();

    public int Connections { get; private set; }

    private async Task AcceptAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                Connections++;
                _ = Task.Run(() => ServeAsync(client));
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using var _ = client;
        try
        {
            var stream = client.GetStream();
            var reader = new MllpFrameReader(PipeReader.Create(stream));
            var writer = new MllpFrameWriter(PipeWriter.Create(stream));
            while (await reader.ReadFrameAsync(_stop.Token) is { } payload)
            {
                var text = System.Text.Encoding.Latin1.GetString(payload);
                Received.Enqueue(text);
                var reply = _reply(text);
                if (reply is null)
                {
                    continue; // never answer
                }

                await writer.WriteAsync(reply, _stop.Token);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or MllpFramingException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        await _loop;
        _stop.Dispose();
    }
}
