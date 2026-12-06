using System.Diagnostics;
using System.IO.Pipelines;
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
using MedIO.Mllp.Security;
using Microsoft.Extensions.Logging;

namespace MedIO.Mllp.Client;

/// <summary>A failure worth retrying: connect failure, timeout, or a connection that dropped.</summary>
internal sealed class MllpTransientException : Exception
{
    public MllpTransientException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>The partner broke the protocol; retrying will not help.</summary>
internal sealed class MllpProtocolFailure : Exception
{
    public MllpProtocolFailure(string message)
        : base(message)
    {
    }
}

/// <summary>TLS with the partner failed; retrying will not help.</summary>
internal sealed class MllpTlsFailure : Exception
{
    public MllpTlsFailure(string message, Exception inner)
        : base(message, inner)
    {
    }
}

internal readonly record struct AckExchange(AckCode Code, string RawAck, TimeSpan RoundTrip, AckCode? CommitCode = null);

/// <summary>Which acknowledgements a sent message should get: a Release 2 transport ACK, an enhanced commit ACK, an enhanced application ACK. None set means one original-mode ACK.</summary>
internal readonly record struct AckExpectation(bool Release2, bool Commit, bool Application)
{
    public static AckExpectation Original => default;
}

/// <summary>
/// One connection to a partner. A semaphore around write-then-read keeps one message in flight, in call order.
/// Any failure, timeout or cancellation drops the socket, because it may still deliver a late ACK.
/// </summary>
internal sealed class MllpClientConnection : IAsyncDisposable
{
    private readonly MllpFeedSettings _settings;
    private readonly MllpEndpoint _endpoint;
    private readonly IMllpCertificateProvider? _certificates;
    private readonly IMllpCertificateValidator _validator;
    private readonly ILogger _logger;
    private readonly int _index;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Encoding _defaultEncoding;

    private Stream? _stream;
    private MllpFrameReader? _reader;
    private MllpFrameWriter? _writer;
    private bool _everConnected;
    private volatile bool _disposed;

    public MllpClientConnection(
        MllpFeedSettings settings,
        MllpEndpoint endpoint,
        IMllpCertificateProvider? certificates,
        IMllpCertificateValidator validator,
        ILogger logger,
        int index)
    {
        _settings = settings;
        _endpoint = endpoint;
        _certificates = certificates;
        _validator = validator;
        _logger = logger;
        _index = index;
        _defaultEncoding = Hl7Encodings.Get(settings.Encoding);
    }

    /// <summary>Sends one payload and reads its ACK.</summary>
    /// <exception cref="MllpTransientException">Worth retrying.</exception>
    /// <exception cref="MllpProtocolFailure">The reply was not the ACK for this message.</exception>
    /// <exception cref="MllpTlsFailure">The TLS handshake failed.</exception>
    public async Task<AckExchange> ExchangeAsync(byte[] payload, string controlId, AckExpectation expectation, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            await EnsureConnectedAsync(ct);
            var writing = true;
            try
            {
                var started = Stopwatch.GetTimestamp();
                using (var sendCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    sendCts.CancelAfter(_settings.SendTimeout);
                    await _writer!.WriteAsync(payload, sendCts.Token);
                }

                writing = false;
                byte[]? pending = null;
                if (expectation.Release2)
                {
                    var transport = await ReadFrameAsync(ct);
                    switch (transport)
                    {
                        case [MllpFraming.CommitAck]:
                            break;
                        case [MllpFraming.CommitNak]:
                            throw new MllpTransientException("The partner answered with a transport-level NAK.");
                        case { Length: 1 }:
                            throw new MllpProtocolFailure("The partner's reply is not a Release 2 commit ACK or NAK.");
                        default:
                            pending = transport; // the partner refused at the HL7 level without a commit frame; that reply is the answer
                            break;
                    }
                }

                var first = Interpret(pending ?? await ReadFrameAsync(ct), controlId, Stopwatch.GetElapsedTime(started));
                if (!expectation.Commit && !expectation.Application)
                {
                    return first; // original mode: one ACK
                }

                if (first.Code is AckCode.CA && expectation.Application)
                {
                    var second = Interpret(await ReadFrameAsync(ct), controlId, Stopwatch.GetElapsedTime(started));
                    return second.Code is AckCode.AA or AckCode.AE or AckCode.AR
                        ? second with { CommitCode = AckCode.CA }
                        : throw new MllpProtocolFailure("The partner sent a second commit ACK where the application ACK was expected.");
                }

                return first with { RoundTrip = Stopwatch.GetElapsedTime(started), CommitCode = first.Code is AckCode.CA or AckCode.CE or AckCode.CR ? first.Code : null };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                Drop();
                throw;
            }
            catch (OperationCanceledException)
            {
                Drop();
                throw new MllpTransientException(writing ? "Timed out sending the message." : "Timed out waiting for the ACK.");
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or MllpFramingException)
            {
                Drop();
                throw new MllpTransientException("The connection to the partner failed.", ex);
            }
            catch (Exception ex) when (ex is MllpProtocolFailure or MllpTransientException)
            {
                Drop();
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Reads one frame within the ACK timeout. A closed connection is a transient failure.</summary>
    private async Task<byte[]> ReadFrameAsync(CancellationToken ct)
    {
        using var ackCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        ackCts.CancelAfter(_settings.AckTimeout);
        return await _reader!.ReadFrameAsync(ackCts.Token)
            ?? throw new MllpTransientException("The partner closed the connection before sending an ACK.");
    }

    public ValueTask DisposeAsync()
    {
        _disposed = true;
        Drop();
        return ValueTask.CompletedTask;
    }

    private AckExchange Interpret(byte[] frame, string controlId, TimeSpan roundTrip)
    {
        if (!Hl7Encodings.TryMap(Hl7Encodings.ReadCharacterSet(frame), _settings.Encoding, out var encoding))
        {
            encoding = _defaultEncoding;
        }

        string text;
        try
        {
            text = encoding.GetString(frame);
        }
        catch (DecoderFallbackException)
        {
            throw new MllpProtocolFailure("The partner's reply is not valid text in its declared encoding.");
        }

        if (!AckParser.TryParse(text, out var code, out var ackedId))
        {
            throw new MllpProtocolFailure("The partner's reply is not an ACK.");
        }

        return ackedId == controlId
            ? new AckExchange(code, text, roundTrip)
            : throw new MllpProtocolFailure("The partner's ACK is for a different message (MSA-2 does not match MSH-10).");
    }

    private async Task EnsureConnectedAsync(CancellationToken ct)
    {
        if (_stream is not null)
        {
            return;
        }

        Stream? stream = null;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(_settings.ConnectTimeout);
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(_endpoint.Host, _endpoint.Port, cts.Token);
            }
            catch
            {
                socket.Dispose();
                throw;
            }

            SocketTuning.Apply(socket);
            stream = new NetworkStream(socket, ownsSocket: true);
            if (_settings.Transport != MllpTransport.PlainTcp)
            {
                stream = await AuthenticateAsync(stream, cts.Token);
            }

            _stream = stream;
            _reader = new MllpFrameReader(PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true)), _settings.MaxMessageBytes);
            _writer = new MllpFrameWriter(PipeWriter.Create(stream, new StreamPipeWriterOptions(leaveOpen: true)));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            stream?.Dispose();
            throw;
        }
        catch (OperationCanceledException)
        {
            stream?.Dispose();
            throw new MllpTransientException("Timed out connecting to the partner.");
        }
        catch (AuthenticationException ex)
        {
            stream?.Dispose();
            throw new MllpTlsFailure("The TLS handshake with the partner failed.", ex);
        }
        catch (Exception ex) when (ex is IOException or SocketException)
        {
            stream?.Dispose();
            throw new MllpTransientException("Could not connect to the partner.", ex);
        }

        if (_everConnected)
        {
            MllpTelemetry.Reconnects.Add(1, MllpTelemetry.Tags(_settings.PartnerName, _settings.FeedName));
        }

        _everConnected = true;
        ClientLog.Connected(_logger, _settings.PartnerName, _settings.FeedName, _index);
    }

    private async Task<SslStream> AuthenticateAsync(Stream inner, CancellationToken ct)
    {
        var ssl = new SslStream(inner, leaveInnerStreamOpen: false);
        var options = new SslClientAuthenticationOptions
        {
            TargetHost = _endpoint.Host,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            RemoteCertificateValidationCallback = (_, remote, chain, errors) =>
                _validator.Validate(remote is null ? null : remote as X509Certificate2 ?? new X509Certificate2(remote), chain, errors, MllpTlsRole.Client),
        };
        if (_settings.Transport == MllpTransport.MutualTls)
        {
            var certificate = await _certificates!.GetCertificateAsync(_settings.CertificateRef!, ct);
            options.ClientCertificates = [certificate];
        }

        try
        {
            await ssl.AuthenticateAsClientAsync(options, ct);
        }
        catch
        {
            await ssl.DisposeAsync();
            throw;
        }

        return ssl;
    }

    private void Drop()
    {
        var stream = _stream;
        _stream = null;
        _reader = null;
        _writer = null;
        stream?.Dispose();
    }
}
