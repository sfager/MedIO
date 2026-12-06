using System.Buffers;
using System.IO.Pipelines;

namespace MedIO.Mllp.Framing;

/// <summary>
/// Splits an MLLP byte stream into HL7 payloads. Bytes before a start block are discarded, a frame
/// interrupted by a new start block or a bad trailer is dropped and the reader resynchronizes,
/// and a payload above the size limit is a fatal error.
/// </summary>
/// <remarks>Not thread-safe: one reader per connection, one read at a time.</remarks>
internal sealed class MllpFrameReader
{
    private readonly PipeReader _reader;
    private readonly int _maxMessageBytes;

    // True once a start block has been seen; the unconsumed buffer then begins at that start block.
    private bool _inFrame;

    // Bytes after the start block already examined and known to hold no framing byte.
    private long _scanned;

    public MllpFrameReader(PipeReader reader, int maxMessageBytes = MllpFraming.DefaultMaxMessageBytes)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxMessageBytes);
        _reader = reader;
        _maxMessageBytes = maxMessageBytes;
    }

    /// <summary>Total bytes skipped outside any frame (junk before a start block, stray bytes after a bad trailer).</summary>
    public long DiscardedBytes { get; private set; }

    /// <summary>Total frames dropped because of a second start block or a missing trailer.</summary>
    public int MalformedFrames { get; private set; }

    /// <summary>Reads the next payload, without the start block and trailer.</summary>
    /// <returns>The payload, or <see langword="null"/> when the stream ended between frames.</returns>
    /// <exception cref="MllpFrameTooLargeException">The payload exceeds the size limit.</exception>
    /// <exception cref="MllpFramingException">The stream ended inside a frame.</exception>
    public async ValueTask<byte[]?> ReadFrameAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            var result = await _reader.ReadAsync(cancellationToken);
            if (result.IsCanceled)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            var buffer = result.Buffer;
            byte[]? frame;
            SequencePosition consumed;
            SequencePosition examined;
            try
            {
                frame = TryParse(buffer, out consumed, out examined);
            }
            catch
            {
                _reader.AdvanceTo(buffer.Start);
                throw;
            }

            _reader.AdvanceTo(consumed, examined);
            if (frame is not null)
            {
                return frame;
            }

            if (result.IsCompleted)
            {
                return _inFrame
                    ? throw new MllpFramingException("The stream ended inside an MLLP frame.")
                    : null;
            }
        }
    }

    private byte[]? TryParse(ReadOnlySequence<byte> buffer, out SequencePosition consumed, out SequencePosition examined)
    {
        var data = buffer;
        while (true)
        {
            if (!_inFrame)
            {
                var start = data.PositionOf(MllpFraming.StartBlock);
                if (start is null)
                {
                    DiscardedBytes += data.Length;
                    consumed = examined = buffer.End;
                    return null;
                }

                DiscardedBytes += data.Slice(data.Start, start.Value).Length;
                data = data.Slice(start.Value);
                _inFrame = true;
                _scanned = 0;
            }

            // data begins at the start block.
            var offset = IndexOfFramingByte(data.Slice(1 + _scanned), out var found);
            if (offset < 0)
            {
                if (data.Length - 1 > _maxMessageBytes)
                {
                    throw new MllpFrameTooLargeException(_maxMessageBytes);
                }

                _scanned = data.Length - 1;
                consumed = data.Start;
                examined = data.End;
                return null;
            }

            var payloadLength = _scanned + offset;
            if (payloadLength > _maxMessageBytes)
            {
                throw new MllpFrameTooLargeException(_maxMessageBytes);
            }

            if (found == MllpFraming.StartBlock)
            {
                // A new frame began before this one ended: drop the partial frame and resync at the new start.
                MalformedFrames++;
                data = data.Slice(1 + payloadLength);
                _inFrame = false;
                continue;
            }

            var endBlockIndex = 1 + payloadLength;
            if (data.Length <= endBlockIndex + 1)
            {
                // The carriage return has not arrived yet; look at the end block again next time.
                _scanned = payloadLength;
                consumed = data.Start;
                examined = data.End;
                return null;
            }

            if (data.Slice(endBlockIndex + 1, 1).FirstSpan[0] == MllpFraming.CarriageReturn)
            {
                var payload = data.Slice(1, payloadLength).ToArray();
                consumed = examined = data.GetPosition(endBlockIndex + 2);
                _inFrame = false;
                return payload;
            }

            // End block without the trailer: drop the frame and rescan from the byte after the end block.
            MalformedFrames++;
            data = data.Slice(endBlockIndex + 1);
            _inFrame = false;
        }
    }

    private static long IndexOfFramingByte(ReadOnlySequence<byte> sequence, out byte found)
    {
        long position = 0;
        foreach (var segment in sequence)
        {
            var index = segment.Span.IndexOfAny(MllpFraming.StartBlock, MllpFraming.EndBlock);
            if (index >= 0)
            {
                found = segment.Span[index];
                return position + index;
            }

            position += segment.Length;
        }

        found = 0;
        return -1;
    }
}
