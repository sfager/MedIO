using System.Diagnostics;
using System.IO.Pipelines;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using MedIO.Mllp.Acks;
using MedIO.Mllp.Configuration;
using MedIO.Mllp.Diagnostics;
using MedIO.Mllp.Encodings;
using MedIO.Mllp.Framing;
using MedIO.Mllp.Net;
using MedIO.Mllp.Parsing;
using MedIO.Mllp.Security;
using MedIO.Mllp.Storage;
using Microsoft.Extensions.Logging;

namespace MedIO.Mllp.Server;

/// <summary>What the server resolved once for a bind address: its feeds, router, parsers and TLS settings.</summary>
internal sealed class MllpListener
{
    public required MllpEndpoint Endpoint { get; init; }

    public required Socket Socket { get; init; }

    public required IReadOnlyList<MllpFeedSettings> Feeds { get; init; }

    public required MllpFeedRouter Router { get; init; }

    public required IReadOnlyDictionary<string, IHl7Parser> Parsers { get; init; }

    /// <summary>The store of each feed that has one, by <see cref="Key"/>; feeds with <c>Store: None</c> are absent.</summary>
    public IReadOnlyDictionary<string, IMllpMessageStore> Stores { get; init; } = new Dictionary<string, IMllpMessageStore>();

    public required MllpTransport Transport { get; init; }

    public string? CertificateRef { get; init; }

    public required bool RequireClientCertificate { get; init; }

    /// <summary>Client certificates allowed to connect; empty means any that passes validation.</summary>
    public IReadOnlyList<MllpCertificateRule> ClientCertificateRules { get; init; } = [];

    /// <summary>Remote networks allowed to connect, or <see langword="null"/> for any.</summary>
    public MllpIpAllowlist? RemoteNetworks { get; init; }

    /// <summary>The largest limit among the listener's feeds; the connection reads before it knows the feed.</summary>
    public required int MaxMessageBytes { get; init; }

    public required TimeSpan IdleReadTimeout { get; init; }

    public IPEndPoint BoundEndPoint => (IPEndPoint)Socket.LocalEndPoint!;

    public static string Key(string partner, string feed) => $"{partner}\u0000{feed}";
}

/// <summary>
/// One accepted socket: secures it, reads frames, routes and decodes each message, calls the handler
/// and writes the ACK before reading the next frame.
/// </summary>
internal sealed class MllpConnection
{
    private static readonly TimeSpan s_handshakeTimeout = TimeSpan.FromSeconds(10);
    private static readonly MshOnlyParser s_routingParser = new();

    private readonly Socket _socket;
    private readonly MllpListener _listener;
    private readonly IMllpMessageHandler _handler;
    private readonly IMllpCertificateProvider? _certificates;
    private readonly IMllpCertificateValidator _validator;
    private readonly ILogger _logger;
    private readonly MllpDebugGate? _debug;
    private readonly IMllpDedupeCache? _dedupe;
    private readonly TimeSpan _dedupeWindow;
    private readonly AckBuilder _acks = new();
    private readonly string _remote;
    private readonly string _listenEndpoint;
    private readonly EndPoint? _remoteEndPoint;

    public MllpConnection(
        Socket socket,
        MllpListener listener,
        IMllpMessageHandler handler,
        IMllpCertificateProvider? certificates,
        IMllpCertificateValidator validator,
        ILogger logger,
        MllpDebugGate? debug = null,
        IMllpDedupeCache? dedupe = null,
        TimeSpan dedupeWindow = default)
    {
        _socket = socket;
        _listener = listener;
        _handler = handler;
        _certificates = certificates;
        _validator = validator;
        _debug = debug;
        _dedupe = dedupe;
        _dedupeWindow = dedupeWindow > TimeSpan.Zero ? dedupeWindow : TimeSpan.FromMinutes(10);
        _logger = logger;
        _remoteEndPoint = socket.RemoteEndPoint;
        _remote = _remoteEndPoint?.ToString() ?? "unknown";
        _listenEndpoint = listener.Endpoint.ToString();
        Id = Guid.NewGuid().ToString("N")[..8];
    }

    // Messages on one connection are processed one at a time, so these describe the message being handled.
    private long _receivedAt;
    private string _storeTag = "none";

    public string Id { get; }

    /// <summary>Serves the connection until the peer leaves, a fatal error occurs, <paramref name="drain"/> asks it to finish, or <paramref name="hardStop"/> cancels it.</summary>
    /// <param name="drain">Stops reading new frames; a message already being handled still gets its ACK.</param>
    /// <param name="hardStop">Abandons everything, including a running handler.</param>
    public async Task RunAsync(CancellationToken drain, CancellationToken hardStop)
    {
        ServerLog.ConnectionOpened(_logger, Id, _remote, _listenEndpoint);
        try
        {
            SocketTuning.Apply(_socket);
            Stream stream = new NetworkStream(_socket, ownsSocket: false);
            if (_listener.Transport != MllpTransport.PlainTcp)
            {
                var secured = await AuthenticateAsync(stream, hardStop);
                if (secured is null)
                {
                    return;
                }

                stream = secured;
            }

            await using (stream)
            {
                await ServeAsync(stream, drain, hardStop);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
        {
            // The peer went away or the server is stopping; nothing more to do for this connection.
        }
        finally
        {
            _socket.Dispose();
            ServerLog.ConnectionClosed(_logger, Id, _remote);
        }
    }

    /// <summary>
    /// Without a required client certificate, a client that sends none is fine; one that does send one is still judged:
    /// first by the validator (chain), then by the partner allowlist on subject and issuer.
    /// </summary>
    private bool ValidateClientCertificate(X509Certificate? remote, X509Chain? chain, SslPolicyErrors errors, bool required)
    {
        if (remote is null)
        {
            return !required;
        }

        var certificate = remote as X509Certificate2 ?? new X509Certificate2(remote);
        if (!_validator.Validate(certificate, chain, errors, MllpTlsRole.Server))
        {
            return false;
        }

        if (_listener.ClientCertificateRules.Count > 0 && !MllpCertificateAllowlist.Matches(certificate, _listener.ClientCertificateRules))
        {
            MllpTelemetry.ConnectionsDenied.Add(1);
            ServerLog.ClientCertificateNotAllowed(_logger, Id, _remote, certificate.SubjectName.Name);
            return false;
        }

        return true;
    }

    private async Task<SslStream?> AuthenticateAsync(Stream inner, CancellationToken hardStop)
    {
        var ssl = new SslStream(inner, leaveInnerStreamOpen: false);
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(hardStop);
            cts.CancelAfter(s_handshakeTimeout);
            var certificate = await _certificates!.GetCertificateAsync(_listener.CertificateRef!, cts.Token);
            var clientCertificateRequired = _listener.Transport == MllpTransport.MutualTls || _listener.RequireClientCertificate;
            var options = new SslServerAuthenticationOptions
            {
                ServerCertificate = certificate,
                ClientCertificateRequired = clientCertificateRequired,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                RemoteCertificateValidationCallback = (_, remote, chain, errors) =>
                    ValidateClientCertificate(remote, chain, errors, clientCertificateRequired),
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            };
            await ssl.AuthenticateAsServerAsync(options, cts.Token);
            return ssl;
        }
        catch (Exception ex) when (ex is AuthenticationException or IOException or OperationCanceledException or SocketException)
        {
            if (!hardStop.IsCancellationRequested)
            {
                ServerLog.TlsHandshakeFailed(_logger, ex, Id, _remote);
            }

            await ssl.DisposeAsync();
            return null;
        }
    }

    private async Task ServeAsync(Stream stream, CancellationToken drain, CancellationToken hardStop)
    {
        var reader = new MllpFrameReader(PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true)), _listener.MaxMessageBytes);
        using var writer = new AckChannel(new MllpFrameWriter(PipeWriter.Create(stream, new StreamPipeWriterOptions(leaveOpen: true))));
        long reportedJunk = 0;
        var reportedMalformed = 0;

        while (!drain.IsCancellationRequested)
        {
            byte[]? payload;
            using (var readCts = CancellationTokenSource.CreateLinkedTokenSource(drain, hardStop))
            {
                readCts.CancelAfter(_listener.IdleReadTimeout);
                try
                {
                    payload = await reader.ReadFrameAsync(readCts.Token);
                }
                catch (OperationCanceledException)
                {
                    if (!drain.IsCancellationRequested && !hardStop.IsCancellationRequested)
                    {
                        ServerLog.IdleTimeout(_logger, Id, _remote);
                    }

                    return;
                }
                catch (MllpFrameTooLargeException ex)
                {
                    MllpTelemetry.FramingErrors.Add(1, new KeyValuePair<string, object?>(MllpTelemetry.ReasonTag, "oversize"));
                    ServerLog.FrameTooLarge(_logger, Id, ex.MaxMessageBytes);
                    return;
                }
                catch (MllpFramingException)
                {
                    MllpTelemetry.FramingErrors.Add(1, new KeyValuePair<string, object?>(MllpTelemetry.ReasonTag, "truncated"));
                    ServerLog.TruncatedFrame(_logger, Id);
                    return;
                }
            }

            ReportFramingProblems(reader, ref reportedJunk, ref reportedMalformed);
            if (payload is null || !await ProcessAsync(payload, writer, hardStop))
            {
                return;
            }
        }
    }

    private void ReportFramingProblems(MllpFrameReader reader, ref long reportedJunk, ref int reportedMalformed)
    {
        if (reader.DiscardedBytes > reportedJunk)
        {
            MllpTelemetry.FramingErrors.Add(1, new KeyValuePair<string, object?>(MllpTelemetry.ReasonTag, "junk"));
            ServerLog.JunkDiscarded(_logger, Id, reader.DiscardedBytes - reportedJunk);
            reportedJunk = reader.DiscardedBytes;
        }

        if (reader.MalformedFrames > reportedMalformed)
        {
            var count = reader.MalformedFrames - reportedMalformed;
            MllpTelemetry.FramingErrors.Add(count, new KeyValuePair<string, object?>(MllpTelemetry.ReasonTag, "malformed"));
            ServerLog.MalformedFrames(_logger, Id, count);
            reportedMalformed = reader.MalformedFrames;
        }
    }

    /// <returns><see langword="false"/> when the connection must close.</returns>
    private async Task<bool> ProcessAsync(byte[] payload, AckChannel writer, CancellationToken hardStop)
    {
        _receivedAt = Stopwatch.GetTimestamp();
        _storeTag = "none";
        if (payload.Length == 1 && payload[0] is MllpFraming.CommitAck or MllpFraming.CommitNak)
        {
            return true; // a peer's transport-level commit ACK/NAK has nothing to answer
        }

        // MSH is ASCII-safe in every supported encoding, so Latin-1 (one char per byte) is enough to route before decoding properly.
        Hl7Header routing;
        try
        {
            routing = s_routingParser.ParseHeader(Encoding.Latin1.GetString(payload));
        }
        catch (Hl7ParseException)
        {
            routing = new Hl7Header();
        }

        if (routing.ControlId.Length == 0)
        {
            MllpTelemetry.FramingErrors.Add(1, new KeyValuePair<string, object?>(MllpTelemetry.ReasonTag, "no_msh"));
            ServerLog.UnreadableMsh(_logger, Id);
            return false;
        }

        var feed = _listener.Router.Match(routing);
        if (feed is null)
        {
            ServerLog.NoFeedMatch(_logger, Id, routing.MessageType, routing.ControlId);
            var ackEncoding = Hl7Encodings.TryResolve(payload, MessageEncoding.Ascii, out var e) ? e : Hl7Encodings.Get(MessageEncoding.Ascii);
            return await SendAckAsync(writer, routing, AckCode.AR, AckError.UnsupportedMessageType, ackEncoding, "none", "none", payload.Length, 0, hardStop);
        }

        var plan = AckPlan.For(feed, routing);
        _storeTag = string.Equals(feed.Store, MllpStoreRegistry.None, StringComparison.OrdinalIgnoreCase) ? "none" : "stored";
        var tags =MllpTelemetry.Tags(feed.PartnerName, feed.FeedName);
        MllpTelemetry.MessagesReceived.Add(1, tags);
        using var activity = MllpTelemetry.ActivitySource.StartActivity("mllp.receive", ActivityKind.Server);
        activity?.SetTag(MllpTelemetry.PartnerTag, feed.PartnerName);
        activity?.SetTag(MllpTelemetry.FeedTag, feed.FeedName);
        activity?.SetTag("hl7.message_type", routing.MessageType);
        activity?.SetTag("hl7.control_id", routing.ControlId);

        if (!Hl7Encodings.TryResolve(payload, feed.Encoding, out var encoding))
        {
            ServerLog.Unreadable(_logger, Id, feed.PartnerName, feed.FeedName, routing.MessageType, routing.ControlId, "unsupported MSH-18");
            return await RejectAsync(writer, plan, routing, AckError.UnsupportedEncoding, Hl7Encodings.Get(feed.Encoding), feed, payload.Length, hardStop);
        }

        string text;
        try
        {
            text = encoding.GetString(payload);
        }
        catch (DecoderFallbackException)
        {
            ServerLog.Unreadable(_logger, Id, feed.PartnerName, feed.FeedName, routing.MessageType, routing.ControlId, "invalid bytes for the declared encoding");
            return await RejectAsync(writer, plan, routing, AckError.UnsupportedEncoding, encoding, feed, payload.Length, hardStop);
        }

        var parser = _listener.Parsers[MllpListener.Key(feed.PartnerName, feed.FeedName)];
        Hl7Header header;
        try
        {
            header = parser.ParseHeader(text);
        }
        catch (Hl7ParseException)
        {
            ServerLog.Unreadable(_logger, Id, feed.PartnerName, feed.FeedName, routing.MessageType, routing.ControlId, "unreadable MSH");
            return await RejectAsync(writer, plan, routing, AckError.RequiredFieldMissing, encoding, feed, payload.Length, hardStop);
        }

        var started = Stopwatch.GetTimestamp();
        if (_debug is { IsActive: true })
        {
            var structure = Hl7Redactor.Structure(text);
            ServerLog.MessageStructure(_logger, Id, header.MessageType, header.ControlId, structure);
        }

        var stored = new StoredMessage
        {
            Partner = feed.PartnerName,
            Feed = feed.FeedName,
            SenderApplication = header.SendingApplication,
            SenderFacility = header.SendingFacility,
            MessageType = header.MessageType,
            ControlId = header.ControlId,
            PartitionKey = feed.PartitionKey switch
            {
                PartitionKeyField.Pid3 => header.PatientId,
                PartitionKeyField.Pv119 => header.VisitNumber,
                _ => null,
            },
            Text = text,
            ReceivedAt = DateTimeOffset.UtcNow,
        };

        // Order: dedupe cache, then the feed's store (together the "commit"), then the handler. The first two can answer on their own.
        var early = await AnswerWithoutHandlerAsync(feed, stored, hardStop);
        if (early.Abort)
        {
            return false; // the server is shutting down hard; the sender will retry
        }

        if (early.CommitFailed)
        {
            return await RefuseCommitAsync(writer, plan, header, early.Result?.Reason ?? "Message store unavailable", encoding, feed, payload.Length, hardStop);
        }

        if (!await SendCommitAsync(writer, plan, header, encoding, feed, payload.Length, hardStop))
        {
            return false;
        }

        var sender = plan.Enhanced
            ? new ApplicationAckSender(this, writer, plan, header, encoding, feed, stored.DedupeKey, payload.Length, started)
            : null;
        var outcome = early.Result ?? await DispatchAsync(feed, parser, header, text, sender, hardStop);
        if (outcome is null)
        {
            return false; // the server is shutting down hard; the sender will retry
        }

        var duration = Stopwatch.GetElapsedTime(started);
        MllpTelemetry.HandlerDuration.Record(duration.TotalSeconds, tags);
        if (outcome.IsDeferred)
        {
            activity?.SetTag(MllpTelemetry.AckCodeTag, "deferred");
            return true; // the handler sends the application ACK itself; the connection keeps reading
        }

        activity?.SetTag(MllpTelemetry.AckCodeTag, outcome.Code.ToString());
        if (sender is not null)
        {
            // Enhanced: the application ACK is gated by MSH-16. If the handler already sent it through DeferredAck, do not send a second.
            return sender.AlreadySent || await sender.SendAsync(outcome, early.Result is null || early.RememberResult, hardStop);
        }

        if (early.Result is null || early.RememberResult)
        {
            await RememberAsync(feed, stored.DedupeKey, outcome.Code, hardStop);
        }

        AckError? error = outcome.Code == AckCode.AA ? null : new AckError("207", outcome.Reason ?? AckError.ApplicationInternalError.Text);
        return await SendAckAsync(writer, header, outcome.Code, error, encoding, feed.PartnerName, feed.FeedName, payload.Length, duration.TotalMilliseconds, hardStop);
    }

    /// <summary>Sends the commit-level acknowledgements for a message that was committed: the Release 2 transport ACK, then <c>CA</c> if MSH-15 asks for it.</summary>
    private async Task<bool> SendCommitAsync(AckChannel writer, AckPlan plan, Hl7Header header, Encoding encoding, MllpFeedSettings feed, int size, CancellationToken hardStop)
    {
        if (plan.Release2 && !await WriteTransportAckAsync(writer, MllpFraming.CommitAck, hardStop))
        {
            return false;
        }

        return !plan.Enhanced
            || !plan.WantsCommit(AckCode.CA)
            || await SendAckAsync(writer, header, AckCode.CA, null, encoding, feed.PartnerName, feed.FeedName, size, 0, hardStop);
    }

    /// <summary>The message could not be committed (the store is down): a Release 2 NAK, a commit reject (<c>CR</c>) in enhanced mode, otherwise <c>AR</c>. The sender should retry.</summary>
    private async Task<bool> RefuseCommitAsync(AckChannel writer, AckPlan plan, Hl7Header header, string reason, Encoding encoding, MllpFeedSettings feed, int size, CancellationToken hardStop) =>
        plan.Release2
            ? await WriteTransportAckAsync(writer, MllpFraming.CommitNak, hardStop)
            : await RejectAsync(writer, plan, header, new AckError("207", reason), encoding, feed, size, hardStop);

    /// <summary>Refuses a message that cannot be read: <c>CR</c> in enhanced mode (if MSH-15 asks for a commit ACK), otherwise <c>AR</c>.</summary>
    private async Task<bool> RejectAsync(AckChannel writer, AckPlan plan, Hl7Header header, AckError error, Encoding encoding, MllpFeedSettings feed, int size, CancellationToken hardStop)
    {
        if (!plan.Enhanced)
        {
            return await SendAckAsync(writer, header, AckCode.AR, error, encoding, feed.PartnerName, feed.FeedName, size, 0, hardStop);
        }

        return !plan.WantsCommit(AckCode.CR)
            || await SendAckAsync(writer, header, AckCode.CR, error, encoding, feed.PartnerName, feed.FeedName, size, 0, hardStop);
    }

    private static async Task<bool> WriteTransportAckAsync(AckChannel writer, byte code, CancellationToken hardStop)
    {
        try
        {
            return await writer.WriteAsync(new[] { code }, hardStop);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>
    /// Sends the application ACK of an enhanced-mode message, once, either when the handler returns or later through
    /// <see cref="MllpMessage.DeferredAck"/>. MSH-16 decides whether anything is written.
    /// </summary>
    private sealed class ApplicationAckSender : IMllpDeferredAck
    {
        private readonly MllpConnection _connection;
        private readonly AckChannel _writer;
        private readonly AckPlan _plan;
        private readonly Hl7Header _header;
        private readonly Encoding _encoding;
        private readonly MllpFeedSettings _feed;
        private readonly string _dedupeKey;
        private readonly int _size;
        private readonly long _started;
        private int _sent;

        public ApplicationAckSender(MllpConnection connection, AckChannel writer, AckPlan plan, Hl7Header header, Encoding encoding, MllpFeedSettings feed, string dedupeKey, int size, long started)
        {
            _connection = connection;
            _writer = writer;
            _plan = plan;
            _header = header;
            _encoding = encoding;
            _feed = feed;
            _dedupeKey = dedupeKey;
            _size = size;
            _started = started;
        }

        public bool AlreadySent => Volatile.Read(ref _sent) == 1;

        public ValueTask<bool> SendAsync(MllpHandlerResult result, CancellationToken ct) => SendAsync(result, remember: true, ct);

        public async ValueTask<bool> SendAsync(MllpHandlerResult result, bool remember, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(result);
            if (result.IsDeferred)
            {
                throw new ArgumentException("A deferred ACK cannot itself be deferred.", nameof(result));
            }

            if (Interlocked.Exchange(ref _sent, 1) == 1)
            {
                return false;
            }

            if (remember)
            {
                await _connection.RememberAsync(_feed, _dedupeKey, result.Code, ct);
            }

            if (!_plan.WantsApplication(result.Code))
            {
                return true;
            }

            AckError? error = result.Code == AckCode.AA ? null : new AckError("207", result.Reason ?? AckError.ApplicationInternalError.Text);
            return await _connection.SendAckAsync(_writer, _header, result.Code, error, _encoding, _feed.PartnerName, _feed.FeedName, _size, Stopwatch.GetElapsedTime(_started).TotalMilliseconds, ct, measureLatency: false);
        }
    }

    private readonly record struct EarlyAnswer(MllpHandlerResult? Result, bool RememberResult, bool Abort, bool CommitFailed = false);

    /// <summary>
    /// Consults the dedupe cache, then saves to the feed's store. A cache hit or a store duplicate answers the message here, so the
    /// handler never sees a retry. A store failure answers <c>AR</c> so the sender retries. A cache failure is logged and ignored.
    /// </summary>
    private async Task<EarlyAnswer> AnswerWithoutHandlerAsync(MllpFeedSettings feed, StoredMessage message, CancellationToken hardStop)
    {
        try
        {
            if (_dedupe is not null)
            {
                AckCode? seen = null;
                try
                {
                    seen = await _dedupe.TryGetAsync(message.DedupeKey, hardStop);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    ServerLog.DedupeCacheFailed(_logger, ex, Id, feed.PartnerName, feed.FeedName, "read");
                }

                if (seen is { } code)
                {
                    MllpTelemetry.DedupeHits.Add(1, new TagList { { MllpTelemetry.PartnerTag, feed.PartnerName }, { MllpTelemetry.FeedTag, feed.FeedName }, { "mllp.source", "cache" } });
                    ServerLog.DuplicateAnswered(_logger, Id, feed.PartnerName, feed.FeedName, message.MessageType, message.ControlId, code, "cache");
                    return new EarlyAnswer(ResultFor(code), false, false);
                }
            }

            if (!_listener.Stores.TryGetValue(MllpListener.Key(feed.PartnerName, feed.FeedName), out var store))
            {
                return default;
            }

            var started = Stopwatch.GetTimestamp();
            bool saved;
            try
            {
                saved = await store.SaveAsync(message, hardStop);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                MllpTelemetry.StoreDuration.Record(Stopwatch.GetElapsedTime(started).TotalSeconds, StoreTags(feed, "failed"));
                ServerLog.StoreFailed(_logger, ex, Id, feed.PartnerName, feed.FeedName, message.MessageType, message.ControlId);
                return new EarlyAnswer(MllpHandlerResult.Reject("Message store unavailable"), false, false, CommitFailed: true);
            }

            MllpTelemetry.StoreDuration.Record(Stopwatch.GetElapsedTime(started).TotalSeconds, StoreTags(feed, saved ? "saved" : "duplicate"));
            if (saved)
            {
                return default;
            }

            MllpTelemetry.DedupeHits.Add(1, new TagList { { MllpTelemetry.PartnerTag, feed.PartnerName }, { MllpTelemetry.FeedTag, feed.FeedName }, { "mllp.source", "store" } });
            ServerLog.DuplicateAnswered(_logger, Id, feed.PartnerName, feed.FeedName, message.MessageType, message.ControlId, AckCode.AA, "store");
            return new EarlyAnswer(MllpHandlerResult.Accept(), true, false);
        }
        catch (OperationCanceledException) when (hardStop.IsCancellationRequested)
        {
            return new EarlyAnswer(null, false, true);
        }
    }

    private static TagList StoreTags(MllpFeedSettings feed, string result) =>
        new() { { MllpTelemetry.PartnerTag, feed.PartnerName }, { MllpTelemetry.FeedTag, feed.FeedName }, { MllpTelemetry.ResultTag, result } };

    private static MllpHandlerResult ResultFor(AckCode code) =>
        code == AckCode.AA ? MllpHandlerResult.Accept() : MllpHandlerResult.Error($"Duplicate of a message already answered {code}");

    /// <summary>Remembers <c>AA</c> and <c>AE</c> for the dedupe window; an <c>AR</c> asks for a retry, so it is never remembered.</summary>
    private async Task RememberAsync(MllpFeedSettings feed, string key, AckCode code, CancellationToken hardStop)
    {
        if (_dedupe is null || code is not (AckCode.AA or AckCode.AE))
        {
            return;
        }

        try
        {
            await _dedupe.SetAsync(key, code, _dedupeWindow, hardStop);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ServerLog.DedupeCacheFailed(_logger, ex, Id, feed.PartnerName, feed.FeedName, "write");
        }
        catch (OperationCanceledException) when (hardStop.IsCancellationRequested)
        {
            // Shutting down; the message was answered, and the worst case is one extra handling on a retry.
        }
    }

    /// <returns>The handler's result, or <see langword="null"/> if a hard stop cancelled the wait.</returns>
    private async Task<MllpHandlerResult?> DispatchAsync(MllpFeedSettings feed, IHl7Parser parser, Hl7Header header, string text, IMllpDeferredAck? deferredAck, CancellationToken hardStop)
    {
        using var handlerCts = CancellationTokenSource.CreateLinkedTokenSource(hardStop);
        Task<MllpHandlerResult>? task = null;
        try
        {
            var message = new MllpMessage
            {
                Text = text,
                Header = header,
                Parsed = parser.Parse(text),
                Partner = feed.PartnerName,
                Feed = feed.FeedName,
                ConnectionId = Id,
                RemoteEndPoint = _remoteEndPoint,
                DeferredAck = deferredAck,
            };
            task = _handler.HandleAsync(message, handlerCts.Token);
            var result = await task.WaitAsync(feed.HandlerTimeout, hardStop) ?? MllpHandlerResult.Error(AckError.ApplicationInternalError.Text);
            if (result.IsDeferred && deferredAck is null)
            {
                ServerLog.DeferNotAvailable(_logger, Id, feed.PartnerName, feed.FeedName, header.MessageType, header.ControlId);
                return MllpHandlerResult.Error("Deferred acknowledgement is not available");
            }

            return result;
        }
        catch (TimeoutException)
        {
            await handlerCts.CancelAsync();
            Observe(task);
            ServerLog.HandlerTimedOut(_logger, Id, feed.PartnerName, feed.FeedName, header.MessageType, header.ControlId, feed.HandlerTimeout.TotalMilliseconds);
            return MllpHandlerResult.Error("Handler timed out");
        }
        catch (OperationCanceledException) when (hardStop.IsCancellationRequested)
        {
            await handlerCts.CancelAsync(); // disposing the linked source first would otherwise skip cancelling the handler
            Observe(task);
            return null;
        }
        catch (Exception ex)
        {
            ServerLog.HandlerFailed(_logger, ex, Id, feed.PartnerName, feed.FeedName, header.MessageType, header.ControlId);
            return MllpHandlerResult.Error(AckError.ApplicationInternalError.Text);
        }
    }

    /// <summary>A handler we stopped waiting for may still fault later; observe it so it does not surface as an unobserved exception.</summary>
    private static void Observe(Task? task) =>
        task?.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    private async Task<bool> SendAckAsync(
        AckChannel writer,
        Hl7Header request,
        AckCode code,
        AckError? error,
        Encoding encoding,
        string partner,
        string feed,
        int size,
        double durationMs,
        CancellationToken hardStop,
        bool measureLatency = true)
    {
        try
        {
            if (!await writer.WriteAsync(_acks.BuildBytes(request, code, encoding, error), hardStop))
            {
                return false;
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
            return false;
        }

        MllpTelemetry.AcksSent.Add(1, new TagList { { MllpTelemetry.PartnerTag, partner }, { MllpTelemetry.FeedTag, feed }, { MllpTelemetry.AckCodeTag, code.ToString() } });
        if (measureLatency)
        {
            var elapsed = Stopwatch.GetElapsedTime(_receivedAt);
            MllpTelemetry.ServerAckDuration.Record(
                elapsed.TotalSeconds,
                new TagList { { MllpTelemetry.PartnerTag, partner }, { MllpTelemetry.FeedTag, feed }, { MllpTelemetry.StoreTag, _storeTag } });
            var target = _storeTag == "none" ? MllpTelemetry.StorelessAckTarget : MllpTelemetry.StoredAckTarget;
            MllpTelemetry.ServerAckSlo.Add(
                1,
                new TagList
                {
                    { MllpTelemetry.PartnerTag, partner },
                    { MllpTelemetry.FeedTag, feed },
                    { MllpTelemetry.StoreTag, _storeTag },
                    { MllpTelemetry.SloTag, elapsed <= target ? "met" : "missed" },
                });
        }

        if (code is AckCode.CA or AckCode.CE or AckCode.CR)
        {
            ServerLog.CommitAnswered(_logger, Id, partner, feed, request.MessageType, request.ControlId, code);
        }
        else
        {
            ServerLog.MessageHandled(_logger, Id, partner, feed, request.MessageType, request.ControlId, size, code, durationMs);
        }

        return true;
    }
}
