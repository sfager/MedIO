using System.IO.Pipelines;

namespace MedIO.Mllp.Framing;

/// <summary>Writes HL7 payloads as MLLP frames (<c>VT payload FS CR</c>) with one flush per frame.</summary>
internal sealed class MllpFrameWriter
{
    private readonly PipeWriter _writer;

    public MllpFrameWriter(PipeWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        _writer = writer;
    }

    /// <summary>Frames <paramref name="payload"/> and flushes it.</summary>
    /// <exception cref="ArgumentException">The payload contains a start or end block byte, which would corrupt framing.</exception>
    /// <exception cref="IOException">The reading side closed before the frame was flushed.</exception>
    public async ValueTask WriteAsync(ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)
    {
        if (payload.Span.IndexOfAny(MllpFraming.StartBlock, MllpFraming.EndBlock) >= 0)
        {
            throw new ArgumentException("The payload contains an MLLP framing byte (0x0B or 0x1C).", nameof(payload));
        }

        WriteFrame(payload.Span);
        var result = await _writer.FlushAsync(cancellationToken);
        if (result.IsCompleted)
        {
            throw new IOException("The output was closed before the MLLP frame was flushed.");
        }
    }

    private void WriteFrame(ReadOnlySpan<byte> payload)
    {
        var span = _writer.GetSpan(payload.Length + 3);
        span[0] = MllpFraming.StartBlock;
        payload.CopyTo(span[1..]);
        span[1 + payload.Length] = MllpFraming.EndBlock;
        span[2 + payload.Length] = MllpFraming.CarriageReturn;
        _writer.Advance(payload.Length + 3);
    }
}
