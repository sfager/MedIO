using System.Globalization;

namespace MedIO.Mllp.Storage;

/// <summary>A received message handed to a store to save before it is acknowledged.</summary>
/// <remarks><see cref="ToString"/> omits <see cref="Text"/>, because the body is PHI.</remarks>
public sealed record StoredMessage
{
    /// <summary>The partner whose feed matched the message.</summary>
    public required string Partner { get; init; }

    /// <summary>The feed that matched the message.</summary>
    public required string Feed { get; init; }

    /// <summary>MSH-3, the sending application.</summary>
    public required string SenderApplication { get; init; }

    /// <summary>MSH-4, the sending facility.</summary>
    public required string SenderFacility { get; init; }

    /// <summary>MSH-9, the message type.</summary>
    public required string MessageType { get; init; }

    /// <summary>MSH-10, the sender's message control ID. With the partner, sender and facility it identifies a message for duplicate detection.</summary>
    public required string ControlId { get; init; }

    /// <summary>The value of the feed's partition key (PID-3 or PV1-19), or <see langword="null"/> when the feed has none. Stores that order by key use it.</summary>
    public string? PartitionKey { get; init; }

    /// <summary>The decoded message, segments separated by carriage returns.</summary>
    public required string Text { get; init; }

    /// <summary>When the server received the message.</summary>
    public required DateTimeOffset ReceivedAt { get; init; }

    /// <summary>
    /// The identity used for duplicate detection: partner, MSH-3, MSH-4 and MSH-10. Stable across retries and replicas.
    /// It holds no patient data.
    /// </summary>
    public string DedupeKey => string.Create(CultureInfo.InvariantCulture, $"{Partner}|{SenderApplication}|{SenderFacility}|{ControlId}");

    /// <summary>Describes the message without its body or partition key.</summary>
    public override string ToString() =>
        $"StoredMessage {{ Partner = {Partner}, Feed = {Feed}, MessageType = {MessageType}, ControlId = {ControlId}, Length = {Text.Length} }}";
}

/// <summary>
/// Durably saves a message before the server acknowledges it (store-and-forward). Select a store per feed with <c>Store</c>.
/// The server calls it once per received message, after the dedupe cache and before the handler.
/// </summary>
public interface IMllpMessageStore
{
    /// <summary>
    /// Saves the message, returning only once it is durable. Returns <see langword="false"/> if a message with the same
    /// <see cref="StoredMessage.DedupeKey"/> was already stored (a client retry), in which case nothing new is saved.
    /// An exception means the message may not be stored; the sender is told to retry (<c>AR</c>).
    /// </summary>
    ValueTask<bool> SaveAsync(StoredMessage message, CancellationToken cancellationToken);
}
