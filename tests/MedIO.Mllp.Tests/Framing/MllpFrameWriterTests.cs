using System.Buffers;
using System.IO.Pipelines;
using MedIO.Mllp.Framing;
using static MedIO.Mllp.Tests.Framing.TestBytes;

namespace MedIO.Mllp.Tests.Framing;

[TestFixture]
public class MllpFrameWriterTests
{
    private sealed class CountingPipeWriter(PipeWriter inner) : PipeWriter
    {
        public int Flushes { get; private set; }

        public override void Advance(int bytes) => inner.Advance(bytes);
        public override Memory<byte> GetMemory(int sizeHint = 0) => inner.GetMemory(sizeHint);
        public override Span<byte> GetSpan(int sizeHint = 0) => inner.GetSpan(sizeHint);
        public override void CancelPendingFlush() => inner.CancelPendingFlush();
        public override void Complete(Exception? exception = null) => inner.Complete(exception);

        public override ValueTask<FlushResult> FlushAsync(CancellationToken cancellationToken = default)
        {
            Flushes++;
            return inner.FlushAsync(cancellationToken);
        }
    }

    private static async Task<byte[]> ReadAllAsync(PipeReader reader)
    {
        var result = await reader.ReadAsync();
        return result.Buffer.ToArray();
    }

    [Test]
    public async Task WriteAsync_Payload_WritesStartBlockPayloadAndTrailer()
    {
        var pipe = new Pipe();
        var writer = new MllpFrameWriter(pipe.Writer);

        await writer.WriteAsync(Ascii("MSH|x"), CancellationToken.None);
        var written = await ReadAllAsync(pipe.Reader);

        Assert.That(written, Is.EqualTo(Frame("MSH|x")));
    }

    [Test]
    public async Task WriteAsync_Payload_FlushesExactlyOnce()
    {
        var pipe = new Pipe();
        var counting = new CountingPipeWriter(pipe.Writer);
        var writer = new MllpFrameWriter(counting);

        await writer.WriteAsync(Ascii("MSH|x"), CancellationToken.None);

        Assert.That(counting.Flushes, Is.EqualTo(1));
    }

    [Test]
    public async Task WriteAsync_EmptyPayload_WritesEmptyFrame()
    {
        var pipe = new Pipe();
        var writer = new MllpFrameWriter(pipe.Writer);

        await writer.WriteAsync(ReadOnlyMemory<byte>.Empty, CancellationToken.None);
        var written = await ReadAllAsync(pipe.Reader);

        Assert.That(written, Is.EqualTo(new[] { Vt, Fs, Cr }));
    }

    [TestCase(Vt)]
    [TestCase(Fs)]
    public void WriteAsync_PayloadContainsFramingByte_Throws(byte forbidden)
    {
        var pipe = new Pipe();
        var writer = new MllpFrameWriter(pipe.Writer);

        Assert.ThrowsAsync<ArgumentException>(async () =>
            await writer.WriteAsync(new byte[] { 0x41, forbidden, 0x42 }, CancellationToken.None));
    }

    [Test]
    public async Task WriteAsync_ThenReadWithFrameReader_RoundTrips()
    {
        var pipe = new Pipe();
        var writer = new MllpFrameWriter(pipe.Writer);
        var reader = new MllpFrameReader(pipe.Reader);

        await writer.WriteAsync(Ascii("MSH|a\rPID|b\r"), CancellationToken.None);
        var payload = await reader.ReadFrameAsync(CancellationToken.None);

        Assert.That(payload, Is.EqualTo(Ascii("MSH|a\rPID|b\r")));
    }
}
