using System.Net.Sockets;
using MedIO.Mllp.Framing;

namespace MedIO.Mllp.Server;

/// <summary>
/// The write side of one connection. Acknowledgements can now be written from more than one place (the read loop, and a handler that
/// deferred its application ACK), so writes take a lock and a closed connection answers <see langword="false"/> instead of throwing.
/// </summary>
internal sealed class AckChannel : IDisposable
{
    private readonly MllpFrameWriter _writer;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile bool _closed;

    public AckChannel(MllpFrameWriter writer)
    {
        _writer = writer;
    }

    /// <summary>Writes one frame. Returns <see langword="false"/> when the connection is closed or the write failed.</summary>
    public async ValueTask<bool> WriteAsync(ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)
    {
        if (_closed)
        {
            return false;
        }

        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return false;
        }

        try
        {
            if (_closed)
            {
                return false;
            }

            await _writer.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            _closed = true;
            return false;
        }
        finally
        {
            try
            {
                _gate.Release();
            }
            catch (ObjectDisposedException)
            {
                // The connection finished while this write was in flight.
            }
        }
    }

    public void Dispose()
    {
        _closed = true;
        _gate.Dispose();
    }
}
