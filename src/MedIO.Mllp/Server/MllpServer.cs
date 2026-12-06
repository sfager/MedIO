using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using MedIO.Mllp.Configuration;
using MedIO.Mllp.Diagnostics;
using MedIO.Mllp.Parsing;
using MedIO.Mllp.Security;
using MedIO.Mllp.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MedIO.Mllp.Server;

/// <summary>
/// Accepts MLLP connections for every feed that sets <c>Listen</c>, routes each message to its feed,
/// calls the <see cref="IMllpMessageHandler"/> and acknowledges it. Feeds with the same <c>Listen</c> share a port.
/// </summary>
/// <remarks>
/// On stop it stops accepting, closes idle connections, lets handlers that are already running finish and ACK
/// for up to <see cref="MllpOptions.ShutdownGracePeriod"/>, then closes what is left.
/// </remarks>
public sealed class MllpServer : BackgroundService
{
    private const int ListenBacklog = 128;

    private readonly IMllpFeedCatalog _catalog;
    private readonly MllpOptions _options;
    private readonly IMllpMessageHandler _handler;
    private readonly MllpParserRegistry _parsers;
    private readonly IMllpCertificateValidator _validator;
    private readonly IMllpCertificateProvider? _certificates;
    private readonly MllpDebugGate? _debug;
    private readonly MllpStoreRegistry? _stores;
    private readonly IMllpDedupeCache? _dedupe;
    private readonly ILogger<MllpServer> _logger;

    private readonly CancellationTokenSource _drain = new();
    private readonly CancellationTokenSource _hardStop = new();
    private readonly ConcurrentDictionary<long, Task> _connections = new();
    private readonly SemaphoreSlim _slots;
    private List<MllpListener> _listeners = [];
    private long _nextConnectionId;

    internal MllpServer(
        IMllpFeedCatalog catalog,
        IOptions<MllpOptions> options,
        IMllpMessageHandler handler,
        MllpParserRegistry parsers,
        IMllpCertificateValidator validator,
        IMllpCertificateProvider? certificates,
        ILogger<MllpServer> logger,
        MllpDebugGate? debug = null,
        MllpStoreRegistry? stores = null,
        IMllpDedupeCache? dedupe = null)
    {
        _catalog = catalog;
        _debug = debug;
        _stores = stores;
        _dedupe = dedupe;
        _options = options.Value;
        _handler = handler;
        _parsers = parsers;
        _validator = validator;
        _certificates = certificates;
        _logger = logger;
        _slots = new SemaphoreSlim(_options.MaxConnections, _options.MaxConnections);
    }

    /// <summary>The address a feed's listener is bound to, including the port the OS chose when <c>Listen</c> used port 0.</summary>
    /// <exception cref="InvalidOperationException">The feed is not served, or the server has not started.</exception>
    public IPEndPoint GetBoundEndPoint(string partner, string feed)
    {
        var key = MllpListener.Key(partner, feed);
        return _listeners.FirstOrDefault(l => l.Parsers.ContainsKey(key))?.BoundEndPoint
            ?? throw new InvalidOperationException($"Feed '{partner}/{feed}' has no listener; set Listen and start the server first.");
    }

    /// <inheritdoc />
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        _listeners = await BindListenersAsync(cancellationToken);
        await base.StartAsync(cancellationToken);
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var acceptToken = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, _drain.Token);
        await Task.WhenAll(_listeners.Select(l => AcceptLoopAsync(l, acceptToken.Token)));
    }

    /// <inheritdoc />
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await _drain.CancelAsync();
        foreach (var listener in _listeners)
        {
            listener.Socket.Dispose();
        }

        var all = Task.WhenAll(_connections.Values);
        var grace = _options.ShutdownGracePeriod;
        try
        {
            if (await Task.WhenAny(all, Task.Delay(grace, cancellationToken)) != all)
            {
                ServerLog.ShutdownForced(_logger, grace.TotalSeconds, _connections.Count);
                await _hardStop.CancelAsync();
                await Task.WhenAny(all, Task.Delay(TimeSpan.FromSeconds(2), CancellationToken.None));
            }
        }
        catch (OperationCanceledException)
        {
            await _hardStop.CancelAsync();
        }

        await base.StopAsync(cancellationToken);
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        foreach (var listener in _listeners)
        {
            listener.Socket.Dispose();
        }

        _drain.Dispose();
        _hardStop.Dispose();
        _slots.Dispose();
        base.Dispose();
    }

    private async Task<List<MllpListener>> BindListenersAsync(CancellationToken cancellationToken)
    {
        var listeners = new List<MllpListener>();
        try
        {
            var groups = _catalog.Feeds
                .Where(f => f.Listen is not null)
                .GroupBy(f => f.Listen!.Value.ToString(), StringComparer.OrdinalIgnoreCase);
            foreach (var group in groups)
            {
                listeners.Add(await BindAsync(group.ToList(), cancellationToken));
            }
        }
        catch
        {
            foreach (var listener in listeners)
            {
                listener.Socket.Dispose();
            }

            throw;
        }

        return listeners;
    }

    private async Task<MllpListener> BindAsync(List<MllpFeedSettings> feeds, CancellationToken cancellationToken)
    {
        var first = feeds[0];
        var endpoint = first.Listen!.Value;

        if (first.Transport != MllpTransport.PlainTcp)
        {
            if (string.IsNullOrWhiteSpace(first.CertificateRef))
            {
                throw new InvalidOperationException($"Feed '{first.PartnerName}/{first.FeedName}' listens with {first.Transport} but has no CertificateRef.");
            }

            if (_certificates is null)
            {
                throw new InvalidOperationException($"Feed '{first.PartnerName}/{first.FeedName}' listens with {first.Transport}; register an IMllpCertificateProvider.");
            }
        }

        var parsers = new Dictionary<string, IHl7Parser>(StringComparer.OrdinalIgnoreCase);
        foreach (var feed in feeds)
        {
            parsers[MllpListener.Key(feed.PartnerName, feed.FeedName)] = _parsers.Get(feed.Parser);
        }

        var storesByFeed = new Dictionary<string, IMllpMessageStore>(StringComparer.OrdinalIgnoreCase);
        foreach (var feed in feeds.Where(f => !MllpStoreRegistry.IsNone(f.Store)))
        {
            storesByFeed[MllpListener.Key(feed.PartnerName, feed.FeedName)] = (_stores ?? throw new InvalidOperationException($"Feed '{feed.PartnerName}/{feed.FeedName}' uses Store '{feed.Store}', but no stores are registered."))
                .Get(feed.Store);
        }

        var address = await ResolveAsync(endpoint.Host, cancellationToken);
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                // Lets a restarted server rebind while old connections linger in TIME_WAIT. Not set on Windows, where it would allow port sharing.
                socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            }

            socket.Bind(new IPEndPoint(address, endpoint.Port));
            socket.Listen(ListenBacklog);
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        MllpIpAllowlist.TryCreate(first.AllowedRemoteNetworks, out var remoteNetworks, out _); // already validated at startup
        var listener = new MllpListener
        {
            Endpoint = endpoint,
            Socket = socket,
            Feeds = feeds,
            Router = new MllpFeedRouter(feeds),
            Parsers = parsers,
            Stores = storesByFeed,
            Transport = first.Transport,
            CertificateRef = first.CertificateRef,
            RequireClientCertificate = first.RequireClientCertificate,
            ClientCertificateRules = first.AllowedClientCertificates,
            RemoteNetworks = remoteNetworks,
            MaxMessageBytes = feeds.Max(f => f.MaxMessageBytes),
            IdleReadTimeout = feeds.Max(f => f.IdleReadTimeout),
        };
        var feedNames = string.Join(", ", feeds.Select(f => $"{f.PartnerName}/{f.FeedName}"));
        ServerLog.ListenerStarted(_logger, listener.BoundEndPoint, feedNames);
        return listener;
    }

    private static async Task<IPAddress> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        if (IPAddress.TryParse(host, out var literal))
        {
            return literal;
        }

        var addresses = await Dns.GetHostAddressesAsync(host, cancellationToken);
        return addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
            ?? addresses.FirstOrDefault()
            ?? throw new InvalidOperationException($"Listen host '{host}' did not resolve to an address.");
    }

    private async Task AcceptLoopAsync(MllpListener listener, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            Socket client;
            try
            {
                client = await listener.Socket.AcceptAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }
            catch (SocketException ex) when (cancellationToken.IsCancellationRequested || ex.SocketErrorCode is SocketError.OperationAborted or SocketError.Interrupted)
            {
                return;
            }
            catch (SocketException ex)
            {
                ServerLog.AcceptFailed(_logger, ex, listener.BoundEndPoint.ToString());
                await DelayQuietlyAsync(TimeSpan.FromMilliseconds(100), cancellationToken);
                continue;
            }

            if (listener.RemoteNetworks is { } networks && client.RemoteEndPoint is IPEndPoint remote && !networks.Allows(remote.Address))
            {
                MllpTelemetry.ConnectionsDenied.Add(1);
                ServerLog.ConnectionDenied(_logger, remote.ToString(), listener.BoundEndPoint.ToString());
                client.Dispose();
                continue;
            }

            if (!_slots.Wait(0, CancellationToken.None))
            {
                MllpTelemetry.RejectedConnections.Add(1);
                ServerLog.ConnectionRejected(_logger, client.RemoteEndPoint?.ToString() ?? "unknown", _options.MaxConnections);
                client.Dispose();
                continue;
            }

            StartConnection(client, listener);
        }
    }

    private void StartConnection(Socket client, MllpListener listener)
    {
        var id = Interlocked.Increment(ref _nextConnectionId);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _connections[id] = finished.Task;
        var connection = new MllpConnection(client, listener, _handler, _certificates, _validator, _logger, _debug, _dedupe, _options.DedupeWindow);
        _ = Task.Run(async () =>
        {
            MllpTelemetry.ActiveConnections.Add(1);
            try
            {
                await connection.RunAsync(_drain.Token, _hardStop.Token);
            }
            finally
            {
                MllpTelemetry.ActiveConnections.Add(-1);
                _slots.Release();
                _connections.TryRemove(id, out _);
                finished.SetResult();
            }
        });
    }

    private static async Task DelayQuietlyAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(delay, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Stopping; the accept loop checks the token next.
        }
    }
}
