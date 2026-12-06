using MedIO.Mllp.Acks;

namespace MedIO.Mllp.Client;

/// <summary>Sends HL7 messages to one partner feed and waits for each ACK.</summary>
public interface IMllpClient
{
    /// <summary>
    /// Sends <paramref name="hl7"/> and returns once the matching ACK arrives. Connects on first use and reuses the connection,
    /// with one message in flight per connection. Connect failures, timeouts and <c>AR</c>/<c>CR</c> answers are retried with
    /// exponential backoff and jitter; an <c>AE</c>/<c>CE</c> answer is returned as is. Retries can deliver a message twice,
    /// so receivers must tolerate a repeated MSH-10.
    /// </summary>
    /// <param name="hl7">The message, segments separated by carriage returns, starting with MSH and carrying an MSH-10.</param>
    /// <param name="ct">Cancels the send; the connection is then dropped, because a late ACK could otherwise be mistaken for the next one.</param>
    /// <returns>The ACK. For <c>AR</c>/<c>CR</c> this is the last answer after retries ran out.</returns>
    /// <exception cref="ArgumentException">The message has no MSH or MSH-10, cannot be encoded, or exceeds the feed's maximum size.</exception>
    /// <exception cref="MllpSendException">The message could not be delivered after the retries, or TLS failed.</exception>
    /// <exception cref="MllpProtocolException">The partner's reply was not the ACK for this message.</exception>
    ValueTask<MllpAckResult> SendAsync(string hl7, CancellationToken ct);
}

/// <summary>Hands out the client for a partner feed, configured from <c>MedIO:Mllp</c>.</summary>
public interface IMllpClientFactory
{
    /// <summary>Gets the client for a feed; the same instance is returned for the same partner and feed, ignoring case.</summary>
    /// <exception cref="KeyNotFoundException">The partner or feed is not configured.</exception>
    /// <exception cref="InvalidOperationException">The feed has no <c>Endpoint</c>, or its TLS settings cannot be met.</exception>
#pragma warning disable CA1716 // 'Get' is the name the design specifies for the factory (docs/design.md, Client design).
    IMllpClient Get(string partner, string feed);
#pragma warning restore CA1716
}

/// <summary>An ACK for a sent message.</summary>
/// <param name="Code">MSA-1 of the final ACK: the application ACK, or the commit ACK when that is all the message asked for.</param>
/// <param name="RawAck">The ACK as received, decoded.</param>
/// <param name="RoundTrip">Time from writing the message to reading the ACK, for the attempt that was answered.</param>
/// <param name="Attempts">How many times the message was sent, including the first.</param>
public sealed record MllpAckResult(AckCode Code, string RawAck, TimeSpan RoundTrip, int Attempts)
{
    /// <summary>The commit ACK (<c>CA</c>, <c>CE</c> or <c>CR</c>) that came before the application ACK, in enhanced mode; otherwise <see langword="null"/>.</summary>
    public AckCode? CommitCode { get; init; }

    /// <summary>Describes the result without the ACK text.</summary>
    public override string ToString() => $"MllpAckResult {{ Code = {Code}, RoundTrip = {RoundTrip}, Attempts = {Attempts} }}";
}

/// <summary>A message could not be delivered. Messages never include message content, because it is PHI.</summary>
public class MllpSendException : Exception
{
    /// <summary>Creates the exception.</summary>
    public MllpSendException(string message, int attempts, Exception? innerException = null)
        : base(message, innerException)
    {
        Attempts = attempts;
    }

    /// <summary>How many times the message was sent.</summary>
    public int Attempts { get; }
}

/// <summary>The partner's reply broke the protocol (not an ACK, or an ACK for another message); the connection was closed.</summary>
public sealed class MllpProtocolException : MllpSendException
{
    /// <summary>Creates the exception.</summary>
    public MllpProtocolException(string message, int attempts)
        : base(message, attempts)
    {
    }
}
