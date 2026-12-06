using System.Net;
using MedIO.Mllp.Acks;
using MedIO.Mllp.Parsing;

namespace MedIO.Mllp.Server;

/// <summary>A received HL7 message handed to <see cref="IMllpMessageHandler"/>.</summary>
/// <remarks><see cref="ToString"/> omits <see cref="Text"/>, because the body is PHI.</remarks>
public sealed record MllpMessage
{
    /// <summary>The decoded message, segments separated by carriage returns.</summary>
    public required string Text { get; init; }

    /// <summary>The MSH fields read by the feed's parser.</summary>
    public required Hl7Header Header { get; init; }

    /// <summary>The parser's full model of the message, or <see langword="null"/> when the parser builds none (as <see cref="MshOnlyParser"/>).</summary>
    public object? Parsed { get; init; }

    /// <summary>The partner whose feed matched the message.</summary>
    public required string Partner { get; init; }

    /// <summary>The feed that matched the message.</summary>
    public required string Feed { get; init; }

    /// <summary>Identifies the connection the message arrived on, for correlating logs.</summary>
    public required string ConnectionId { get; init; }

    /// <summary>The sender's address.</summary>
    public EndPoint? RemoteEndPoint { get; init; }

    /// <summary>Describes the message without its body.</summary>
    public override string ToString() =>
        $"MllpMessage {{ Partner = {Partner}, Feed = {Feed}, MessageType = {Header.MessageType}, ControlId = {Header.ControlId}, Length = {Text.Length} }}";
}

/// <summary>What the handler decided about a message; the library turns it into the ACK.</summary>
public sealed class MllpHandlerResult
{
    private MllpHandlerResult(AckCode code, string? reason)
    {
        Code = code;
        Reason = reason;
    }

    /// <summary>The ACK code the sender receives.</summary>
    public AckCode Code { get; }

    /// <summary>The reason sent to the sender in the ERR segment. It leaves the process, so it must not contain PHI.</summary>
    public string? Reason { get; }

    /// <summary>The message was handled: <c>AA</c>.</summary>
    public static MllpHandlerResult Accept() => new(AckCode.AA, null);

    /// <summary>The message could not be processed: <c>AE</c>. Senders do not auto-retry. <paramref name="reason"/> must not contain PHI.</summary>
    public static MllpHandlerResult Error(string reason) => new(AckCode.AE, Require(reason));

    /// <summary>The message is refused for now: <c>AR</c>. Senders may retry. <paramref name="reason"/> must not contain PHI.</summary>
    public static MllpHandlerResult Reject(string reason) => new(AckCode.AR, Require(reason));

    private static string Require(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return reason;
    }
}

/// <summary>
/// The one piece a hosting app writes. The library handles framing, TLS, timeouts and ACKs; the handler
/// decides what to do with each message. An exception becomes <c>AE</c>; running past the feed's <c>HandlerTimeout</c> cancels
/// <c>ct</c> and answers <c>AE</c>.
/// </summary>
public interface IMllpMessageHandler
{
    /// <summary>Handles one message. The ACK is written only after this returns, and the next frame is read only after that.</summary>
    Task<MllpHandlerResult> HandleAsync(MllpMessage message, CancellationToken ct);
}
