using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace MedIO.Mllp.Diagnostics;

/// <summary>
/// The <c>MedIO.Mllp</c> meter and activity source. Hosts subscribe to <see cref="Name"/> in OpenTelemetry.
/// </summary>
/// <remarks>Tags carry partner, feed and ACK code only. Instruments and spans must never carry message bodies or other PHI.</remarks>
public static class MllpTelemetry
{
    /// <summary>The name of both the meter and the activity source.</summary>
    public const string Name = "MedIO.Mllp";

    /// <summary>Tag: the partner name.</summary>
    public const string PartnerTag = "mllp.partner";

    /// <summary>Tag: the feed name.</summary>
    public const string FeedTag = "mllp.feed";

    /// <summary>Tag: the ACK code (<c>AA</c>, <c>AE</c>, <c>AR</c>, ...).</summary>
    public const string AckCodeTag = "mllp.ack.code";

    /// <summary>Tag: the outcome of an operation (<c>saved</c>, <c>duplicate</c>, <c>failed</c>, <c>success</c>).</summary>
    public const string ResultTag = "mllp.result";

    /// <summary>Tag: why a framing error happened (<c>oversize</c>, <c>malformed</c>, <c>truncated</c>, <c>junk</c>).</summary>
    public const string ReasonTag = "mllp.reason";

    /// <summary>Tag: <c>met</c> or <c>missed</c>, whether an ACK met its latency target.</summary>
    public const string SloTag = "mllp.slo";

    /// <summary>The ACK latency target for a feed without a store (design: p95 within 10 ms).</summary>
    public static readonly TimeSpan StorelessAckTarget = TimeSpan.FromMilliseconds(10);

    /// <summary>The ACK latency target for a store-backed feed (design: p95 within 30 ms).</summary>
    public static readonly TimeSpan StoredAckTarget = TimeSpan.FromMilliseconds(30);

    /// <summary>Tag: <c>stored</c> for a store-backed feed, <c>none</c> for <c>Store: None</c>. Selects the 30 ms or 10 ms ACK SLO.</summary>
    public const string StoreTag = "mllp.store";

    internal static readonly Meter Meter = new(Name);

    internal static readonly ActivitySource ActivitySource = new(Name);

    internal static readonly Counter<long> MessagesReceived =
        Meter.CreateCounter<long>("mllp.messages.received", "{message}", "HL7 messages received by the server and routed to a feed.");

    internal static readonly Counter<long> AcksSent =
        Meter.CreateCounter<long>("mllp.acks.sent", "{ack}", "ACKs written by the server, by ACK code.");

    internal static readonly Histogram<double> HandlerDuration =
        Meter.CreateHistogram<double>("mllp.handler.duration", "s", "Time spent in the message handler.");

    internal static readonly UpDownCounter<long> ActiveConnections =
        Meter.CreateUpDownCounter<long>("mllp.connections.active", "{connection}", "Open server connections.");

    internal static readonly Counter<long> RejectedConnections =
        Meter.CreateCounter<long>("mllp.connections.rejected", "{connection}", "Connections closed at once because MaxConnections was reached.");

    internal static readonly Counter<long> ConnectionsDenied =
        Meter.CreateCounter<long>("mllp.connections.denied", "{connection}", "Connections closed at once because the remote address or client certificate is not on the allowlist.");

    internal static readonly Counter<long> FramingErrors =
        Meter.CreateCounter<long>("mllp.framing.errors", "{error}", "Frames dropped or connections closed because of MLLP framing problems.");

    internal static readonly Histogram<double> ServerAckDuration =
        Meter.CreateHistogram<double>("mllp.server.ack.duration", "s", "Server time from a frame being read to its first ACK being written, by store (stored or none). Deferred application ACKs are excluded.");

    internal static readonly Counter<long> ServerAckSlo =
        Meter.CreateCounter<long>("mllp.server.ack.slo", "{ack}", "Server first ACKs by whether they met the latency target (10 ms for store-less feeds, 30 ms for store-backed), tag mllp.slo = met or missed. p95 within target means met / total >= 0.95; unlike a histogram this survives exporters that drop bucket data.");

    internal static readonly Counter<long> MessagesSent =
        Meter.CreateCounter<long>("mllp.messages.sent", "{message}", "HL7 messages sent by the client and acknowledged, by ACK code.");

    internal static readonly Histogram<double> AckDuration =
        Meter.CreateHistogram<double>("mllp.ack.duration", "s", "Client round trip from first byte written to ACK read.");

    internal static readonly Counter<long> CertificateRefreshes =
        Meter.CreateCounter<long>("mllp.certificates.refreshes", "{refresh}", "Certificate refreshes from Key Vault, by result (success or failure). Alert on failures.");

    internal static readonly Histogram<double> StoreDuration =
        Meter.CreateHistogram<double>("mllp.store.duration", "s", "Time to save a message to its store, by result (saved, duplicate, failed).");

    internal static readonly Counter<long> DedupeHits =
        Meter.CreateCounter<long>("mllp.dedupe.hits", "{message}", "Duplicate messages answered without being handled again, by source (cache or store).");

    internal static readonly Counter<long> StorePurged =
        Meter.CreateCounter<long>("mllp.store.purged", "{message}", "Messages removed from a store because they were older than Retention, by store and kind (message or dead_letter).");

    internal static readonly Counter<long> Retries =
        Meter.CreateCounter<long>("mllp.retries", "{retry}", "Client send attempts repeated after a failure or AR/CR.");

    internal static readonly Counter<long> Reconnects =
        Meter.CreateCounter<long>("mllp.reconnects", "{connection}", "Client connections opened after a previous one was lost or closed.");

    internal static TagList Tags(string partner, string feed) => new() { { PartnerTag, partner }, { FeedTag, feed } };
}
