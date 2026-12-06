using MedIO.Mllp.Server;

namespace MedIO.Mllp.Worker;

/// <summary>
/// The sample handler: accepts every message. Replace it with the real application handler. It never logs or
/// inspects the message body, so the sample cannot leak PHI.
/// </summary>
internal sealed class AcceptingHandler : IMllpMessageHandler
{
    public Task<MllpHandlerResult> HandleAsync(MllpMessage message, CancellationToken ct) =>
        Task.FromResult(MllpHandlerResult.Accept());
}
