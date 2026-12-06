using MedIO.Mllp.Acks;
using Microsoft.Extensions.Logging;

namespace MedIO.Mllp.Server;

/// <summary>
/// Server log events. Fields are connection ID, remote endpoint, partner, feed, MSH-9, MSH-10, ACK code, size and duration.
/// Message bodies, and anything read from them other than MSH-9 and MSH-10, never appear here.
/// </summary>
internal static partial class ServerLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "MLLP listener started on {Endpoint} for feeds {Feeds}")]
    public static partial void ListenerStarted(ILogger logger, object endpoint, string feeds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Accepting a connection on {Endpoint} failed; retrying")]
    public static partial void AcceptFailed(ILogger logger, Exception exception, string endpoint);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Connection from {Remote} closed at once: MaxConnections ({Max}) reached")]
    public static partial void ConnectionRejected(ILogger logger, string remote, int max);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Connection from {Remote} to {Endpoint} closed at once: address is not on the allowlist")]
    public static partial void ConnectionDenied(ILogger logger, string remote, string endpoint);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Connection {ConnectionId} from {Remote}: client certificate (subject {Subject}) is not on the allowlist")]
    public static partial void ClientCertificateNotAllowed(ILogger logger, string connectionId, string remote, string subject);

    [LoggerMessage(Level = LogLevel.Information, Message = "Connection {ConnectionId} {Partner}/{Feed} {MessageType} (MSH-10 {ControlId}): duplicate answered {AckCode} from the {Source}, not handled again")]
    public static partial void DuplicateAnswered(ILogger logger, string connectionId, string partner, string feed, string messageType, string controlId, AckCode ackCode, string source);

    [LoggerMessage(Level = LogLevel.Error, Message = "Connection {ConnectionId} {Partner}/{Feed} {MessageType} (MSH-10 {ControlId}): saving to the store failed; answering AR so the sender retries")]
    public static partial void StoreFailed(ILogger logger, Exception exception, string connectionId, string partner, string feed, string messageType, string controlId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Connection {ConnectionId} {Partner}/{Feed}: the dedupe cache failed ({Operation}); continuing without it")]
    public static partial void DedupeCacheFailed(ILogger logger, Exception exception, string connectionId, string partner, string feed, string operation);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Connection {ConnectionId} {MessageType} (MSH-10 {ControlId}): structure {Structure}")]
    public static partial void MessageStructure(ILogger logger, string connectionId, string messageType, string controlId, string structure);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Connection {ConnectionId} from {Remote} opened on {Endpoint}")]
    public static partial void ConnectionOpened(ILogger logger, string connectionId, string remote, string endpoint);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Connection {ConnectionId} from {Remote} closed")]
    public static partial void ConnectionClosed(ILogger logger, string connectionId, string remote);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Connection {ConnectionId} from {Remote}: TLS handshake failed")]
    public static partial void TlsHandshakeFailed(ILogger logger, Exception? exception, string connectionId, string remote);

    [LoggerMessage(Level = LogLevel.Information, Message = "Connection {ConnectionId} from {Remote} closed after the idle read timeout")]
    public static partial void IdleTimeout(ILogger logger, string connectionId, string remote);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Connection {ConnectionId}: discarded {Bytes} bytes outside any frame")]
    public static partial void JunkDiscarded(ILogger logger, string connectionId, long bytes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Connection {ConnectionId}: dropped {Count} malformed frame(s) and resynchronized")]
    public static partial void MalformedFrames(ILogger logger, string connectionId, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Connection {ConnectionId}: frame exceeds {Max} bytes; closing the connection")]
    public static partial void FrameTooLarge(ILogger logger, string connectionId, int max);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Connection {ConnectionId}: the stream ended inside a frame")]
    public static partial void TruncatedFrame(ILogger logger, string connectionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Connection {ConnectionId}: no readable MSH with a control ID; closing the connection")]
    public static partial void UnreadableMsh(ILogger logger, string connectionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Connection {ConnectionId}: no feed matches {MessageType} (MSH-10 {ControlId}); answering AR")]
    public static partial void NoFeedMatch(ILogger logger, string connectionId, string messageType, string controlId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Connection {ConnectionId}: {Partner}/{Feed} {MessageType} (MSH-10 {ControlId}) cannot be decoded or read ({Reason}); answering AR")]
    public static partial void Unreadable(ILogger logger, string connectionId, string partner, string feed, string messageType, string controlId, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "Connection {ConnectionId}: handler failed for {Partner}/{Feed} {MessageType} (MSH-10 {ControlId}); answering AE")]
    public static partial void HandlerFailed(ILogger logger, Exception exception, string connectionId, string partner, string feed, string messageType, string controlId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Connection {ConnectionId}: handler for {Partner}/{Feed} {MessageType} (MSH-10 {ControlId}) exceeded {TimeoutMs} ms; answering AE")]
    public static partial void HandlerTimedOut(ILogger logger, string connectionId, string partner, string feed, string messageType, string controlId, double timeoutMs);

    [LoggerMessage(Level = LogLevel.Information, Message = "Connection {ConnectionId}: {Partner}/{Feed} {MessageType} (MSH-10 {ControlId}), {Bytes} bytes, ACK {AckCode} in {DurationMs} ms")]
    public static partial void MessageHandled(ILogger logger, string connectionId, string partner, string feed, string messageType, string controlId, int bytes, AckCode ackCode, double durationMs);

    [LoggerMessage(Level = LogLevel.Information, Message = "Connection {ConnectionId}: {Partner}/{Feed} {MessageType} (MSH-10 {ControlId}) commit ACK {AckCode}")]
    public static partial void CommitAnswered(ILogger logger, string connectionId, string partner, string feed, string messageType, string controlId, AckCode ackCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Connection {ConnectionId}: handler for {Partner}/{Feed} {MessageType} (MSH-10 {ControlId}) deferred its ACK but the message did not ask for enhanced acknowledgements; answering AE")]
    public static partial void DeferNotAvailable(ILogger logger, string connectionId, string partner, string feed, string messageType, string controlId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Shutdown grace period ({Seconds} s) elapsed with {Count} connection(s) still busy; closing them")]
    public static partial void ShutdownForced(ILogger logger, double seconds, int count);
}
