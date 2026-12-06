namespace MedIO.Mllp.Configuration;

/// <summary>How a partner link is secured.</summary>
public enum MllpTransport
{
    /// <summary>TLS 1.2+ with a server certificate. The default.</summary>
    Tls,

    /// <summary>TLS with a client certificate as well.</summary>
    MutualTls,

    /// <summary>Plain TCP, only for links already secured at the network layer. Needs <c>AllowPlainTcp: true</c>.</summary>
    PlainTcp,
}

/// <summary>Which acknowledgement protocol a partner uses.</summary>
public enum MllpAckMode
{
    /// <summary>Original mode: <c>AA</c>/<c>AE</c>/<c>AR</c>. The default.</summary>
    Original,

    /// <summary>Enhanced mode: <c>CA</c>/<c>CE</c>/<c>CR</c> and deferred application ACKs, driven by MSH-15/16.</summary>
    Enhanced,
}

/// <summary>The HL7 field that routes a message to one of a feed's connections, so related messages stay in order.</summary>
public enum PartitionKeyField
{
    /// <summary>No partitioning. Only valid with one connection.</summary>
    None,

    /// <summary>PID-3, the patient identifier.</summary>
    Pid3,

    /// <summary>PV1-19, the visit number.</summary>
    Pv119,
}
