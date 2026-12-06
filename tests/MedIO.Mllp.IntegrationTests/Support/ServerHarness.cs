using System.Collections.Concurrent;
using MedIO.Mllp.Configuration;
using MedIO.Mllp.Security;
using MedIO.Mllp.Server;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MedIO.Mllp.IntegrationTests.Support;

/// <summary>An <see cref="IMllpMessageHandler"/> that records what it receives and answers with a delegate.</summary>
internal sealed class RecordingHandler : IMllpMessageHandler
{
    private readonly Func<MllpMessage, CancellationToken, Task<MllpHandlerResult>> _handle;

    public RecordingHandler(Func<MllpMessage, CancellationToken, Task<MllpHandlerResult>>? handle = null) =>
        _handle = handle ?? ((_, _) => Task.FromResult(MllpHandlerResult.Accept()));

    public ConcurrentQueue<MllpMessage> Received { get; } = new();

    public Task<MllpHandlerResult> HandleAsync(MllpMessage message, CancellationToken ct)
    {
        Received.Enqueue(message);
        return _handle(message, ct);
    }
}

/// <summary>Builds and starts an <see cref="MllpServer"/> on loopback ephemeral ports.</summary>
internal sealed class ServerHarness : IAsyncDisposable
{
    private readonly ServiceProvider _provider;
    private bool _stopped;

    private ServerHarness(ServiceProvider provider, MllpServer server, RecordingHandler handler, LogSink logs)
    {
        _provider = provider;
        Server = server;
        Handler = handler;
        Logs = logs;
    }

    public LogSink Logs { get; }

    public MllpServer Server { get; }

    public RecordingHandler Handler { get; }

    public int PortOf(string partner = "P", string feed = "Results") => Server.GetBoundEndPoint(partner, feed).Port;

    /// <summary>Options for one partner "P" with one feed "Results", plain TCP, on 127.0.0.1:0.</summary>
    public static Action<MllpOptions> PlainResults(
        Action<MllpFeedOptions>? feed = null,
        Action<MllpOptions>? root = null,
        string listen = "127.0.0.1:0") =>
        options =>
        {
            var results = new MllpFeedOptions { Preset = "Results" };
            feed?.Invoke(results);
            options.Partners["P"] = new MllpPartnerOptions
            {
                Listen = listen,
                Transport = MllpTransport.PlainTcp,
                AllowPlainTcp = true,
                Feeds = { ["Results"] = results },
            };
            root?.Invoke(options);
        };

    public static async Task<ServerHarness> StartAsync(
        Action<MllpOptions> configure,
        RecordingHandler? handler = null,
        IMllpCertificateProvider? certificates = null,
        IMllpCertificateValidator? validator = null,
        Action<IServiceCollection, IMllpBuilder>? extend = null)
    {
        handler ??= new RecordingHandler();
        var logs = new LogSink();
        var services = new ServiceCollection();
        services.AddSingleton(logs);
        services.AddSingleton(typeof(ILogger<>), typeof(SinkLogger<>));
        services.AddSingleton<IMllpMessageHandler>(handler);
        if (certificates is not null)
        {
            services.AddSingleton(certificates);
        }

        if (validator is not null)
        {
            services.AddSingleton(validator);
        }

        var builder = services.AddMllp(configure).AddMllpServer();
        extend?.Invoke(services, builder);
        var provider = services.BuildServiceProvider();
        var server = provider.GetRequiredService<MllpServer>();
        await server.StartAsync(CancellationToken.None);
        return new ServerHarness(provider, server, handler, logs);
    }

    public async Task StopAsync()
    {
        if (!_stopped)
        {
            _stopped = true;
            await Server.StopAsync(CancellationToken.None);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        await _provider.DisposeAsync();
    }
}
