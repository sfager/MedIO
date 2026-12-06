using System.IO.Pipelines;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using MedIO.Mllp.Acks;
using MedIO.Mllp.Framing;

namespace MedIO.Mllp.IntegrationTests.Support;

internal sealed record ReceivedAck(AckCode Code, string ControlId, string Text, byte[] Bytes);

/// <summary>A bare socket speaking MLLP, so server tests do not depend on the library client.</summary>
internal sealed class RawMllpClient : IAsyncDisposable
{
    private static readonly TimeSpan s_defaultWait = TimeSpan.FromSeconds(5);

    private readonly TcpClient _tcp;
    private readonly Stream _stream;
    private readonly MllpFrameReader _reader;
    private readonly MllpFrameWriter _writer;

    private RawMllpClient(TcpClient tcp, Stream stream)
    {
        _tcp = tcp;
        _stream = stream;
        _reader = new MllpFrameReader(PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true)));
        _writer = new MllpFrameWriter(PipeWriter.Create(stream, new StreamPipeWriterOptions(leaveOpen: true)));
    }

    public static async Task<RawMllpClient> ConnectAsync(int port, SslClientAuthenticationOptions? tls = null)
    {
        var tcp = new TcpClient { NoDelay = true };
        await tcp.ConnectAsync(IPAddress.Loopback, port);
        Stream stream = tcp.GetStream();
        if (tls is not null)
        {
            var ssl = new SslStream(stream, false);
            await ssl.AuthenticateAsClientAsync(tls);
            stream = ssl;
        }

        return new RawMllpClient(tcp, stream);
    }

    public Task SendAsync(string message, Encoding? encoding = null) =>
        _writer.WriteAsync((encoding ?? Encoding.ASCII).GetBytes(message), CancellationToken.None).AsTask();

    public async Task SendRawBytesAsync(byte[] bytes)
    {
        await _stream.WriteAsync(bytes);
        await _stream.FlushAsync();
    }

    /// <summary>Reads one ACK, or returns <see langword="null"/> if the connection closed first.</summary>
    public async Task<ReceivedAck?> ReadAckAsync(TimeSpan? wait = null)
    {
        using var cts = new CancellationTokenSource(wait ?? s_defaultWait);
        try
        {
            var payload = await _reader.ReadFrameAsync(cts.Token);
            if (payload is null)
            {
                return null;
            }

            var text = Encoding.Latin1.GetString(payload);
            return AckParser.TryParse(text, out var code, out var id)
                ? new ReceivedAck(code, id, text, payload)
                : throw new InvalidOperationException("The server sent a frame that is not an ACK.");
        }
        catch (IOException)
        {
            return null;
        }
        catch (SocketException)
        {
            return null;
        }
    }

    /// <summary>Reads one frame as it is, or returns <see langword="null"/> if nothing arrives in time or the connection closes.</summary>
    public async Task<byte[]?> TryReadPayloadAsync(TimeSpan? wait = null)
    {
        using var cts = new CancellationTokenSource(wait ?? s_defaultWait);
        try
        {
            return await _reader.ReadFrameAsync(cts.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException)
        {
            return null;
        }
    }

    /// <summary>Waits until the server closes the connection.</summary>
    public async Task<bool> WaitForCloseAsync(TimeSpan? wait = null)
    {
        using var cts = new CancellationTokenSource(wait ?? s_defaultWait);
        try
        {
            while (await _reader.ReadFrameAsync(cts.Token) is not null)
            {
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (IOException)
        {
            return true;
        }
        catch (SocketException)
        {
            return true;
        }
        catch (MllpFramingException)
        {
            return true;
        }
    }

    public ValueTask DisposeAsync()
    {
        _tcp.Dispose();
        return ValueTask.CompletedTask;
    }
}
