using MedIO.Mllp.Server;
using Microsoft.Extensions.Options;

namespace MedIO.Mllp.Worker;

/// <summary>Test knobs for the sample handler, under <c>MedIO:Sample</c>. Both default to off.</summary>
internal sealed class SampleHandlerOptions
{
    /// <summary>Delay before accepting. Raise it above 10 ms (30 ms with a store) to force an ACK latency SLO breach.</summary>
    public TimeSpan HandlerDelay { get; set; }

    /// <summary>Answer every Nth message with <c>AE</c> (0 = never). A value of 1 forces the AE/AR rate alert.</summary>
    public int ErrorEvery { get; set; }
}

/// <summary>
/// The sample handler: accepts every message. Replace it with the real application handler. It never logs or
/// inspects the message body, so the sample cannot leak PHI.
/// </summary>
internal sealed class AcceptingHandler(IOptions<SampleHandlerOptions> options) : IMllpMessageHandler
{
    private readonly SampleHandlerOptions _options = options.Value;
    private long _count;

    public async Task<MllpHandlerResult> HandleAsync(MllpMessage message, CancellationToken ct)
    {
        if (_options.HandlerDelay > TimeSpan.Zero)
        {
            await Task.Delay(_options.HandlerDelay, ct);
        }

        var n = Interlocked.Increment(ref _count);
        return _options.ErrorEvery > 0 && n % _options.ErrorEvery == 0
            ? MllpHandlerResult.Error("Simulated application error")
            : MllpHandlerResult.Accept();
    }
}
