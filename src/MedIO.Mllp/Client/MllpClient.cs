using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using MedIO.Mllp.Acks;
using MedIO.Mllp.Configuration;
using MedIO.Mllp.Diagnostics;
using MedIO.Mllp.Encodings;
using MedIO.Mllp.Parsing;
using MedIO.Mllp.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MedIO.Mllp.Client;

/// <summary>The client for one partner feed: up to three connections, routed by partition key.</summary>
internal sealed class MllpClient : IMllpClient, IAsyncDisposable
{
    private readonly MllpFeedSettings _settings;
    private readonly IHl7Parser _parser;
    private readonly ILogger _logger;
    private readonly MllpDebugGate? _debug;
    private readonly MllpClientConnection[] _connections;
    private readonly TimeSpan _retryBaseDelay;
    private readonly TimeSpan _retryMaxDelay;
    private volatile bool _disposed;

    public MllpClient(
        MllpFeedSettings settings,
        IHl7Parser parser,
        IMllpCertificateProvider? certificates,
        IMllpCertificateValidator validator,
        ILogger logger,
        MllpOptions options,
        MllpDebugGate? debug = null)
    {
        _settings = settings;
        _parser = parser;
        _logger = logger;
        _debug = debug;
        _retryBaseDelay = options.RetryBaseDelay;
        _retryMaxDelay = options.RetryMaxDelay;
        var endpoint = settings.Endpoint!.Value;
        _connections = Enumerable.Range(0, settings.Connections)
            .Select(i => new MllpClientConnection(settings, endpoint, certificates, validator, logger, i))
            .ToArray();
    }

    public async ValueTask<MllpAckResult> SendAsync(string hl7, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(hl7);
        var prepared = Prepare(hl7);
        var tags = MllpTelemetry.Tags(_settings.PartnerName, _settings.FeedName);
        using var activity = MllpTelemetry.ActivitySource.StartActivity("mllp.send", ActivityKind.Client);
        activity?.SetTag(MllpTelemetry.PartnerTag, _settings.PartnerName);
        activity?.SetTag(MllpTelemetry.FeedTag, _settings.FeedName);
        activity?.SetTag("mllp.message.type", prepared.MessageType);
        activity?.SetTag("mllp.message.control_id", prepared.ControlId);

        if (_debug is { IsActive: true })
        {
            var structure = Hl7Redactor.Structure(hl7);
            ClientLog.MessageStructure(_logger, _settings.PartnerName, _settings.FeedName, prepared.MessageType, prepared.ControlId, structure);
        }

        var connection = _connections[PartitionRouter.Select(prepared.PartitionKey, _connections.Length)];
        var attempts = 0;
        Exception? last = null;
        AckExchange? lastRejection = null;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            attempts++;
            string reason;
            try
            {
                var exchange = await connection.ExchangeAsync(prepared.Payload, prepared.ControlId, prepared.Expectation, ct);
                MllpTelemetry.AckDuration.Record(exchange.RoundTrip.TotalSeconds, tags);
                if (exchange.Code is not (AckCode.AR or AckCode.CR))
                {
                    return Finish(exchange, attempts, prepared);
                }

                lastRejection = exchange;
                last = null;
                reason = $"ACK {exchange.Code}";
            }
            catch (MllpTransientException ex)
            {
                last = ex;
                lastRejection = null;
                reason = ex.Message;
            }
            catch (MllpProtocolFailure ex)
            {
                ClientLog.ProtocolError(_logger, _settings.PartnerName, _settings.FeedName, prepared.MessageType, prepared.ControlId, ex.Message);
                throw new MllpProtocolException(ex.Message, attempts);
            }
            catch (MllpTlsFailure ex)
            {
                ClientLog.NotDelivered(_logger, _settings.PartnerName, _settings.FeedName, prepared.MessageType, prepared.ControlId, attempts, ex.Message);
                throw new MllpSendException(ex.Message, attempts, ex.InnerException);
            }

            var retry = attempts; // retries so far + 1 is the next retry number
            if (retry > _settings.MaxRetries)
            {
                break;
            }

            var delay = RetryBackoff.Compute(retry, _retryBaseDelay, _retryMaxDelay, Random.Shared.NextDouble());
            MllpTelemetry.Retries.Add(1, tags);
            ClientLog.Retrying(_logger, _settings.PartnerName, _settings.FeedName, prepared.MessageType, prepared.ControlId, attempts, reason, delay.TotalMilliseconds);
            await Task.Delay(delay, ct);
        }

        if (lastRejection is { } rejection)
        {
            return Finish(rejection, attempts, prepared);
        }

        var failure = last!.Message;
        ClientLog.NotDelivered(_logger, _settings.PartnerName, _settings.FeedName, prepared.MessageType, prepared.ControlId, attempts, failure);
        throw new MllpSendException($"The message was not delivered after {attempts} attempt(s): {failure}", attempts, last);
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        foreach (var connection in _connections)
        {
            await connection.DisposeAsync();
        }
    }

    private MllpAckResult Finish(AckExchange exchange, int attempts, Prepared prepared)
    {
        MllpTelemetry.MessagesSent.Add(1, new TagList
        {
            { MllpTelemetry.PartnerTag, _settings.PartnerName },
            { MllpTelemetry.FeedTag, _settings.FeedName },
            { MllpTelemetry.AckCodeTag, exchange.Code.ToString() },
        });
        ClientLog.Acknowledged(_logger, _settings.PartnerName, _settings.FeedName, prepared.MessageType, prepared.ControlId, prepared.Payload.Length, exchange.Code, exchange.RoundTrip.TotalMilliseconds, attempts);
        return new MllpAckResult(exchange.Code, exchange.RawAck, exchange.RoundTrip, attempts) { CommitCode = exchange.CommitCode };
    }

    private Prepared Prepare(string hl7)
    {
        Hl7Header header;
        try
        {
            header = _parser.ParseHeader(hl7);
        }
        catch (Hl7ParseException)
        {
            throw new ArgumentException("The message does not start with an MSH segment.", nameof(hl7));
        }

        if (string.IsNullOrEmpty(header.ControlId))
        {
            throw new ArgumentException("The message has no MSH-10 control ID.", nameof(hl7));
        }

        if (!Hl7Encodings.TryMap(header.CharacterSet, _settings.Encoding, out var encoding))
        {
            throw new ArgumentException("MSH-18 names a character set that is not supported.", nameof(hl7));
        }

        byte[] payload;
        try
        {
            payload = Hl7Encodings.Strict(encoding).GetBytes(hl7);
        }
        catch (EncoderFallbackException)
        {
            throw new ArgumentException("The message has characters its encoding cannot represent.", nameof(hl7));
        }

        if (payload.Length > _settings.MaxMessageBytes)
        {
            throw new ArgumentException($"The message is {payload.Length} bytes; the feed allows {_settings.MaxMessageBytes}.", nameof(hl7));
        }

        var key = _settings.PartitionKey switch
        {
            PartitionKeyField.Pid3 => header.PatientId,
            PartitionKeyField.Pv119 => header.VisitNumber,
            _ => null,
        };
        return new Prepared(payload, header.ControlId, header.MessageType, key, Expect(header, hl7));
    }

    private readonly record struct Prepared(byte[] Payload, string ControlId, string MessageType, string? PartitionKey, AckExpectation Expectation);

    /// <summary>
    /// What to wait for. Original mode (the default, and any message with MSH-15 and MSH-16 blank) is one ACK. Enhanced mode waits for the commit ACK when
    /// MSH-15 is AL and the application ACK when MSH-16 is AL; the conditional values (SU, ER) are refused, because a sender cannot tell a missing ACK
    /// from one the partner chose not to send.
    /// </summary>
    private AckExpectation Expect(Hl7Header header, string hl7)
    {
        var release2 = _settings.MllpRelease2;
        if (_settings.AckMode != MllpAckMode.Enhanced || (header.AcceptAcknowledgmentType.Length == 0 && header.ApplicationAcknowledgmentType.Length == 0))
        {
            return new AckExpectation(release2, false, false);
        }

        if (header.AcceptAcknowledgmentType is not ("" or "NE" or "AL") || header.ApplicationAcknowledgmentType is not ("" or "NE" or "AL"))
        {
            throw new ArgumentException("Enhanced mode supports MSH-15 and MSH-16 values AL and NE only; SU and ER leave the sender unable to tell a missing ACK from a withheld one.", nameof(hl7));
        }

        var commit = header.AcceptAcknowledgmentType == "AL";
        var application = header.ApplicationAcknowledgmentType == "AL";
        return commit || application
            ? new AckExpectation(release2, commit, application)
            : throw new ArgumentException("MSH-15 and MSH-16 both ask for no acknowledgement, so there is nothing to wait for; set at least one to AL.", nameof(hl7));
    }
}

/// <summary>Creates and caches one <see cref="MllpClient"/> per partner feed.</summary>
internal sealed class MllpClientFactory : IMllpClientFactory, IAsyncDisposable
{
    private readonly IMllpFeedCatalog _catalog;
    private readonly IOptions<MllpOptions> _options;
    private readonly MllpParserRegistry _parsers;
    private readonly IMllpCertificateValidator _validator;
    private readonly IMllpCertificateProvider? _certificates;
    private readonly ConcurrentDictionary<string, Lazy<MllpClient>> _clients = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _disposed;

    public MllpClientFactory(
        IMllpFeedCatalog catalog,
        IOptions<MllpOptions> options,
        MllpParserRegistry parsers,
        IMllpCertificateValidator validator,
        IMllpCertificateProvider? certificates,
        ILogger<MllpClient> logger,
        MllpDebugGate? debug = null)
    {
        _catalog = catalog;
        _debug = debug;
        _options = options;
        _parsers = parsers;
        _validator = validator;
        _certificates = certificates;
        _logger = logger;
    }

    private readonly ILogger _logger;
    private readonly MllpDebugGate? _debug;

    public IMllpClient Get(string partner, string feed)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(partner);
        ArgumentException.ThrowIfNullOrWhiteSpace(feed);
        var settings = _catalog.GetFeed(partner, feed); // KeyNotFoundException when unknown
        return _clients.GetOrAdd($"{settings.PartnerName}/{settings.FeedName}", _ => new Lazy<MllpClient>(() => Create(settings))).Value;
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        foreach (var client in _clients.Values.Where(l => l.IsValueCreated))
        {
            await client.Value.DisposeAsync();
        }
    }

    private MllpClient Create(MllpFeedSettings settings)
    {
        if (settings.Endpoint is null)
        {
            throw new InvalidOperationException($"Feed {settings.PartnerName}/{settings.FeedName} has no Endpoint, so it cannot be used by a client.");
        }

        if (settings.Transport == MllpTransport.MutualTls && (_certificates is null || string.IsNullOrWhiteSpace(settings.CertificateRef)))
        {
            throw new InvalidOperationException(
                $"Feed {settings.PartnerName}/{settings.FeedName} uses MutualTls, which needs a CertificateRef and a registered IMllpCertificateProvider.");
        }

        var parser = _parsers.Get(settings.Parser); // InvalidOperationException when unknown
        return new MllpClient(settings, parser, _certificates, _validator, _logger, _options.Value, _debug);
    }
}
