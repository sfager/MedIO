// FsCheck supplies the arguments of its properties; the NUnit analyzer does not know that.
#pragma warning disable NUnit1027

using System.IO.Pipelines;
using MedIO.Mllp.Framing;
using static MedIO.Mllp.Tests.Framing.TestBytes;

namespace MedIO.Mllp.Tests.Framing;

[TestFixture]
public class MllpFramingPropertyTests
{
    private static byte[] Clean(byte[] bytes) =>
        bytes.Select(b => b is Vt or Fs ? (byte)0x20 : b).ToArray();

    private static IEnumerable<byte[]> Split(byte[] data, int[] sizes)
    {
        var offset = 0;
        var i = 0;
        while (offset < data.Length)
        {
            var size = Math.Max(1, Math.Abs(sizes.Length == 0 ? 1 : sizes[i++ % sizes.Length]) % 17);
            size = Math.Min(size, data.Length - offset);
            yield return data.AsSpan(offset, size).ToArray();
            offset += size;
        }
    }

    [FsCheck.NUnit.Property(MaxTest = 200)]
    public async Task<bool> FrameReader_MessagesChunkedAtRandomBoundaries_RoundTripUnchanged(byte[][] messages, int[] chunkSizes)
    {
        var payloads = messages.Select(Clean).ToArray();
        var wire = Concat(payloads.Select(Frame).ToArray());
        var reader = new MllpFrameReader(PipeReader.Create(new ChunkedStream(Split(wire, chunkSizes))));

        var received = new List<byte[]>();
        while (await reader.ReadFrameAsync(CancellationToken.None) is { } frame)
        {
            received.Add(frame);
        }

        return received.Count == payloads.Length
            && received.Zip(payloads).All(p => p.First.SequenceEqual(p.Second))
            && reader.DiscardedBytes == 0
            && reader.MalformedFrames == 0;
    }

    [FsCheck.NUnit.Property(MaxTest = 200)]
    public async Task<bool> FrameReader_JunkBeforeEachFrame_StillRoundTripsAndCountsJunk(byte[][] messages, byte[][] junk, int[] chunkSizes)
    {
        var payloads = messages.Select(Clean).ToArray();
        var junks = Enumerable.Range(0, payloads.Length)
            .Select(i => junk.Length == 0 ? [] : junk[i % junk.Length].Where(b => b != Vt).ToArray())
            .ToArray();
        var wire = Concat(payloads.Select((p, i) => Concat(junks[i], Frame(p))).ToArray());
        var reader = new MllpFrameReader(PipeReader.Create(new ChunkedStream(Split(wire, chunkSizes))));

        var received = new List<byte[]>();
        while (await reader.ReadFrameAsync(CancellationToken.None) is { } frame)
        {
            received.Add(frame);
        }

        return received.Count == payloads.Length
            && received.Zip(payloads).All(p => p.First.SequenceEqual(p.Second))
            && reader.DiscardedBytes == junks.Sum(j => (long)j.Length);
    }

    [FsCheck.NUnit.Property(MaxTest = 200)]
    public async Task<bool> FrameWriter_ThenReader_RoundTripsAnyPayload(byte[][] messages)
    {
        var payloads = messages.Select(Clean).ToArray();
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 0));
        var writer = new MllpFrameWriter(pipe.Writer);
        foreach (var payload in payloads)
        {
            await writer.WriteAsync(payload, CancellationToken.None);
        }

        await pipe.Writer.CompleteAsync();
        var reader = new MllpFrameReader(pipe.Reader);
        var received = new List<byte[]>();
        while (await reader.ReadFrameAsync(CancellationToken.None) is { } frame)
        {
            received.Add(frame);
        }

        return received.Count == payloads.Length && received.Zip(payloads).All(p => p.First.SequenceEqual(p.Second));
    }
}
