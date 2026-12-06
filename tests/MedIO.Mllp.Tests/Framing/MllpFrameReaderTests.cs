using System.IO.Pipelines;
using System.Text;
using MedIO.Mllp.Framing;
using static MedIO.Mllp.Tests.Framing.TestBytes;

namespace MedIO.Mllp.Tests.Framing;

[TestFixture]
public class MllpFrameReaderTests
{
    private static MllpFrameReader ReaderOver(ChunkedStream stream, int max = 1024 * 1024) =>
        new(PipeReader.Create(stream), max);

    private static string Text(byte[]? payload) => Encoding.ASCII.GetString(payload!);

    [Test]
    public async Task ReadFrameAsync_SingleFrameInOneRead_ReturnsPayload()
    {
        var reader = ReaderOver(ChunkedStream.Of(Frame("MSH|^~\\&|A")));

        var payload = await reader.ReadFrameAsync(CancellationToken.None);

        Assert.That(Text(payload), Is.EqualTo("MSH|^~\\&|A"));
    }

    [Test]
    public async Task ReadFrameAsync_ManyFramesInOneRead_ReturnsEachInOrder()
    {
        var reader = ReaderOver(ChunkedStream.Of(Concat(Frame("one"), Frame("two"), Frame("three"))));

        var first = await reader.ReadFrameAsync(CancellationToken.None);
        var second = await reader.ReadFrameAsync(CancellationToken.None);
        var third = await reader.ReadFrameAsync(CancellationToken.None);
        var end = await reader.ReadFrameAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(Text(first), Is.EqualTo("one"));
            Assert.That(Text(second), Is.EqualTo("two"));
            Assert.That(Text(third), Is.EqualTo("three"));
            Assert.That(end, Is.Null);
        });
    }

    [Test]
    public async Task ReadFrameAsync_FrameSplitAcrossManyReads_ReturnsPayload()
    {
        var reader = ReaderOver(ChunkedStream.ByteByByte(Frame("MSH|split|frame")));

        var payload = await reader.ReadFrameAsync(CancellationToken.None);

        Assert.That(Text(payload), Is.EqualTo("MSH|split|frame"));
    }

    [Test]
    public async Task ReadFrameAsync_TrailerSplitBetweenFsAndCr_ReturnsPayload()
    {
        var reader = ReaderOver(ChunkedStream.Of([Vt, .. Ascii("abc"), Fs], [Cr]));

        var payload = await reader.ReadFrameAsync(CancellationToken.None);

        Assert.That(Text(payload), Is.EqualTo("abc"));
    }

    [Test]
    public async Task ReadFrameAsync_PayloadContainsCr_KeepsSegmentSeparators()
    {
        var reader = ReaderOver(ChunkedStream.Of(Frame("MSH|a\rPID|b\r")));

        var payload = await reader.ReadFrameAsync(CancellationToken.None);

        Assert.That(Text(payload), Is.EqualTo("MSH|a\rPID|b\r"));
    }

    [Test]
    public async Task ReadFrameAsync_EmptyPayload_ReturnsEmptyArray()
    {
        var reader = ReaderOver(ChunkedStream.Of(Frame("")));

        var payload = await reader.ReadFrameAsync(CancellationToken.None);

        Assert.That(payload, Is.Not.Null.And.Empty);
    }

    [Test]
    public async Task ReadFrameAsync_JunkBeforeStartBlock_SkipsJunkAndCountsIt()
    {
        var reader = ReaderOver(ChunkedStream.Of(Concat(Ascii("junk!"), Frame("good"))));

        var payload = await reader.ReadFrameAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(Text(payload), Is.EqualTo("good"));
            Assert.That(reader.DiscardedBytes, Is.EqualTo(5));
            Assert.That(reader.MalformedFrames, Is.EqualTo(0));
        });
    }

    [Test]
    public async Task ReadFrameAsync_JunkInSeparateReadBeforeFrame_SkipsJunkAndCountsIt()
    {
        var reader = ReaderOver(ChunkedStream.Of(Ascii("xx"), Ascii("yyy"), Frame("good")));

        var payload = await reader.ReadFrameAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(Text(payload), Is.EqualTo("good"));
            Assert.That(reader.DiscardedBytes, Is.EqualTo(5));
        });
    }

    [Test]
    public async Task ReadFrameAsync_SecondStartBlockBeforeEndBlock_DropsPartialFrameAndResyncs()
    {
        var reader = ReaderOver(ChunkedStream.Of(Concat([Vt], Ascii("partial"), Frame("whole"))));

        var payload = await reader.ReadFrameAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(Text(payload), Is.EqualTo("whole"));
            Assert.That(reader.MalformedFrames, Is.EqualTo(1));
            Assert.That(reader.DiscardedBytes, Is.EqualTo(0));
        });
    }

    [Test]
    public async Task ReadFrameAsync_EndBlockNotFollowedByCr_DropsFrameAndResyncs()
    {
        var reader = ReaderOver(ChunkedStream.Of(Concat([Vt], Ascii("bad"), [Fs], Ascii("X"), Frame("whole"))));

        var payload = await reader.ReadFrameAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(Text(payload), Is.EqualTo("whole"));
            Assert.That(reader.MalformedFrames, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task ReadFrameAsync_EndBlockFollowedDirectlyByStartBlock_DropsFrameAndKeepsNext()
    {
        var reader = ReaderOver(ChunkedStream.Of(Concat([Vt], Ascii("bad"), [Fs], Frame("next"))));

        var payload = await reader.ReadFrameAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(Text(payload), Is.EqualTo("next"));
            Assert.That(reader.MalformedFrames, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task ReadFrameAsync_PayloadExactlyAtLimit_ReturnsPayload()
    {
        var reader = ReaderOver(ChunkedStream.Of(Frame(new string('a', 100))), max: 100);

        var payload = await reader.ReadFrameAsync(CancellationToken.None);

        Assert.That(payload, Has.Length.EqualTo(100));
    }

    [Test]
    public void ReadFrameAsync_CompleteFrameOverLimit_ThrowsFrameTooLarge()
    {
        var reader = ReaderOver(ChunkedStream.Of(Frame(new string('a', 101))), max: 100);

        Assert.ThrowsAsync<MllpFrameTooLargeException>(async () => await reader.ReadFrameAsync(CancellationToken.None));
    }

    [Test]
    public void ReadFrameAsync_StreamedPayloadOverLimitWithoutEndBlock_ThrowsBeforeBufferingMore()
    {
        var chunks = new[] { [Vt], Ascii(new string('a', 60)), Ascii(new string('a', 60)) };
        var reader = ReaderOver(ChunkedStream.Of(chunks), max: 100);

        Assert.ThrowsAsync<MllpFrameTooLargeException>(async () => await reader.ReadFrameAsync(CancellationToken.None));
    }

    [Test]
    public async Task ReadFrameAsync_EmptyStream_ReturnsNull()
    {
        var reader = ReaderOver(ChunkedStream.Of());

        var payload = await reader.ReadFrameAsync(CancellationToken.None);

        Assert.That(payload, Is.Null);
    }

    [Test]
    public async Task ReadFrameAsync_JunkThenEndOfStream_ReturnsNullAndCountsJunk()
    {
        var reader = ReaderOver(ChunkedStream.Of(Ascii("junk")));

        var payload = await reader.ReadFrameAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(payload, Is.Null);
            Assert.That(reader.DiscardedBytes, Is.EqualTo(4));
        });
    }

    [Test]
    public void ReadFrameAsync_EndOfStreamInsideFrame_ThrowsFramingException()
    {
        var reader = ReaderOver(ChunkedStream.Of(Concat([Vt], Ascii("truncated"))));

        Assert.ThrowsAsync<MllpFramingException>(async () => await reader.ReadFrameAsync(CancellationToken.None));
    }

    [Test]
    public void ReadFrameAsync_EndOfStreamAfterEndBlockBeforeCr_ThrowsFramingException()
    {
        var reader = ReaderOver(ChunkedStream.Of(Concat([Vt], Ascii("abc"), [Fs])));

        Assert.ThrowsAsync<MllpFramingException>(async () => await reader.ReadFrameAsync(CancellationToken.None));
    }

    [Test]
    public void ReadFrameAsync_CancelledToken_ThrowsOperationCanceled()
    {
        var reader = ReaderOver(ChunkedStream.Of(Frame("x")));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.CatchAsync<OperationCanceledException>(async () => await reader.ReadFrameAsync(cts.Token));
    }

    [Test]
    public void Constructor_NonPositiveLimit_Throws()
    {
        var pipe = new Pipe();

        Assert.Throws<ArgumentOutOfRangeException>(() => _ = new MllpFrameReader(pipe.Reader, 0));
    }
}
