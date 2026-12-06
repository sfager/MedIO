namespace MedIO.Mllp.Configuration;

/// <summary>
/// One layer of settings. Every property is optional: an unset (<see langword="null"/>) property
/// leaves the value from the layer below. Layers resolve as library defaults, preset, partner, feed; the last one set wins.
/// </summary>
public class MllpSettings
{
    /// <summary>Remote (client) or listening (server) endpoint as <c>host:port</c>; the port defaults to 2575.</summary>
    public string? Endpoint { get; set; }

    /// <summary>How the link is secured. Default <see cref="MllpTransport.Tls"/>.</summary>
    public MllpTransport? Transport { get; set; }

    /// <summary>Explicit opt-in required for <see cref="MllpTransport.PlainTcp"/>. Default <see langword="false"/>.</summary>
    public bool? AllowPlainTcp { get; set; }

    /// <summary>Name of the certificate in Key Vault. Never a file path or the certificate itself.</summary>
    public string? CertificateRef { get; set; }

    /// <summary>Server only: require and validate a client certificate. Default <see langword="false"/>.</summary>
    public bool? RequireClientCertificate { get; set; }

    /// <summary>Acknowledgement protocol. Default <see cref="MllpAckMode.Original"/>.</summary>
    public MllpAckMode? AckMode { get; set; }

    /// <summary>MLLP Release 2 transport-level commit ACK/NAK. Default off.</summary>
    public bool? MllpRelease2 { get; set; }

    /// <summary>Name of the registered <c>IHl7Parser</c>. Default <c>MshOnly</c>.</summary>
    public string? Parser { get; set; }

    /// <summary>Name of the registered message store. Default <c>None</c>.</summary>
    public string? Store { get; set; }

    /// <summary>Character encoding used when MSH-18 is blank. Default <see cref="MessageEncoding.Utf8"/>.</summary>
    public MessageEncoding? Encoding { get; set; }

    /// <summary>The field that routes messages across connections. Default <see cref="PartitionKeyField.Pid3"/>.</summary>
    public PartitionKeyField? PartitionKey { get; set; }

    /// <summary>Connections per feed, 1 to 3. Default 1.</summary>
    public int? Connections { get; set; }

    /// <summary>Largest accepted message payload in bytes. Default 1 MiB.</summary>
    public int? MaxMessageBytes { get; set; }

    /// <summary>Server: how long a handler may run before the message is answered <c>AE</c>. Default 30 s.</summary>
    public TimeSpan? HandlerTimeout { get; set; }

    /// <summary>Server: close a connection that sends nothing for this long. Default 10 min.</summary>
    public TimeSpan? IdleReadTimeout { get; set; }

    /// <summary>Client: connect timeout. Default 10 s.</summary>
    public TimeSpan? ConnectTimeout { get; set; }

    /// <summary>Client: how long to wait for an ACK. Default 30 s.</summary>
    public TimeSpan? AckTimeout { get; set; }

    /// <summary>Client: retries after a connect failure, timeout or <c>AR</c>/<c>CR</c>. Default 5.</summary>
    public int? MaxRetries { get; set; }

    /// <summary>The library defaults: the bottom layer, with every setting set.</summary>
    internal static MllpSettings LibraryDefaults { get; } = new()
    {
        Transport = MllpTransport.Tls,
        AllowPlainTcp = false,
        RequireClientCertificate = false,
        AckMode = MllpAckMode.Original,
        MllpRelease2 = false,
        Parser = "MshOnly",
        Store = "None",
        Encoding = MessageEncoding.Utf8,
        PartitionKey = PartitionKeyField.Pid3,
        Connections = 1,
        MaxMessageBytes = 1024 * 1024,
        HandlerTimeout = TimeSpan.FromSeconds(30),
        IdleReadTimeout = TimeSpan.FromMinutes(10),
        ConnectTimeout = TimeSpan.FromSeconds(10),
        AckTimeout = TimeSpan.FromSeconds(30),
        MaxRetries = 5,
    };

    /// <summary>Returns a new layer where every setting set in <paramref name="top"/> wins over this one.</summary>
    internal MllpSettings Overlay(MllpSettings top) => new()
    {
        Endpoint = top.Endpoint ?? Endpoint,
        Transport = top.Transport ?? Transport,
        AllowPlainTcp = top.AllowPlainTcp ?? AllowPlainTcp,
        CertificateRef = top.CertificateRef ?? CertificateRef,
        RequireClientCertificate = top.RequireClientCertificate ?? RequireClientCertificate,
        AckMode = top.AckMode ?? AckMode,
        MllpRelease2 = top.MllpRelease2 ?? MllpRelease2,
        Parser = top.Parser ?? Parser,
        Store = top.Store ?? Store,
        Encoding = top.Encoding ?? Encoding,
        PartitionKey = top.PartitionKey ?? PartitionKey,
        Connections = top.Connections ?? Connections,
        MaxMessageBytes = top.MaxMessageBytes ?? MaxMessageBytes,
        HandlerTimeout = top.HandlerTimeout ?? HandlerTimeout,
        IdleReadTimeout = top.IdleReadTimeout ?? IdleReadTimeout,
        ConnectTimeout = top.ConnectTimeout ?? ConnectTimeout,
        AckTimeout = top.AckTimeout ?? AckTimeout,
        MaxRetries = top.MaxRetries ?? MaxRetries,
    };
}
