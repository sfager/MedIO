using MedIO.Mllp.Acks;
using Microsoft.Extensions.Logging;

namespace MedIO.Mllp.Client;

/// <summary>Client log events. Only partner, feed, MSH-9, MSH-10, ACK code, sizes and durations; never message content.</summary>
internal static partial class ClientLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "{Partner}/{Feed} {MessageType} (MSH-10 {ControlId}): structure {Structure}")]
    public static partial void MessageStructure(ILogger logger, string partner, string feed, string messageType, string controlId, string structure);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Partner}/{Feed}: connection {Index} established")]
    public static partial void Connected(ILogger logger, string partner, string feed, int index);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Partner}/{Feed} {MessageType} (MSH-10 {ControlId}): attempt {Attempt} failed ({Reason}); retrying in {DelayMs} ms")]
    public static partial void Retrying(ILogger logger, string partner, string feed, string messageType, string controlId, int attempt, string reason, double delayMs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Partner}/{Feed} {MessageType} (MSH-10 {ControlId}): not delivered after {Attempts} attempt(s) ({Reason})")]
    public static partial void NotDelivered(ILogger logger, string partner, string feed, string messageType, string controlId, int attempts, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Partner}/{Feed} {MessageType} (MSH-10 {ControlId}): protocol error ({Reason}); connection closed")]
    public static partial void ProtocolError(ILogger logger, string partner, string feed, string messageType, string controlId, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Partner}/{Feed} {MessageType} (MSH-10 {ControlId}): {Bytes} bytes, ACK {AckCode} in {RoundTripMs} ms (attempt {Attempt})")]
    public static partial void Acknowledged(ILogger logger, string partner, string feed, string messageType, string controlId, int bytes, AckCode ackCode, double roundTripMs, int attempt);
}
