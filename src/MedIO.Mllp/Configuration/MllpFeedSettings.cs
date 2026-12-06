using System.Globalization;

namespace MedIO.Mllp.Configuration;

/// <summary>A feed's settings after layering library defaults, preset, partner and feed. Every value is final.</summary>
public sealed record MllpFeedSettings
{
    /// <summary>The partner's name.</summary>
    public required string PartnerName { get; init; }

    /// <summary>The feed's name.</summary>
    public required string FeedName { get; init; }

    /// <summary>The preset the feed started from.</summary>
    public required string PresetName { get; init; }

    /// <summary>MSH-9 types the feed carries (<c>*</c> for any), taken from the preset.</summary>
    public required IReadOnlyList<string> MessageTypes { get; init; }

    /// <summary>The endpoint, if configured.</summary>
    public MllpEndpoint? Endpoint { get; init; }

    /// <summary>Server: the address bound for this feed, if it is served.</summary>
    public MllpEndpoint? Listen { get; init; }

    /// <summary>Server: expected MSH-3 on a shared port, or <see langword="null"/> for any.</summary>
    public string? SendingApplication { get; init; }

    /// <summary>Server: expected MSH-4 on a shared port, or <see langword="null"/> for any.</summary>
    public string? SendingFacility { get; init; }

    /// <summary>How the link is secured.</summary>
    public required MllpTransport Transport { get; init; }

    /// <summary>Whether plain TCP is explicitly allowed.</summary>
    public required bool AllowPlainTcp { get; init; }

    /// <summary>Key Vault certificate name, if configured.</summary>
    public string? CertificateRef { get; init; }

    /// <summary>Server: client certificates allowed to connect (subject and issuer); empty means any that passes validation.</summary>
    public IReadOnlyList<MllpCertificateRule> AllowedClientCertificates { get; init; } = [];

    /// <summary>Server: remote networks (CIDR or single IP) allowed to connect; empty means any.</summary>
    public IReadOnlyList<string> AllowedRemoteNetworks { get; init; } = [];

    /// <summary>Server: whether a client certificate is required.</summary>
    public required bool RequireClientCertificate { get; init; }

    /// <summary>Acknowledgement protocol.</summary>
    public required MllpAckMode AckMode { get; init; }

    /// <summary>Whether MLLP Release 2 commit ACK/NAK is on.</summary>
    public required bool MllpRelease2 { get; init; }

    /// <summary>Registered parser name.</summary>
    public required string Parser { get; init; }

    /// <summary>Registered store name.</summary>
    public required string Store { get; init; }

    /// <summary>Encoding used when MSH-18 is blank.</summary>
    public required MessageEncoding Encoding { get; init; }

    /// <summary>The field that routes messages across connections.</summary>
    public required PartitionKeyField PartitionKey { get; init; }

    /// <summary>Connections, 1 to 3.</summary>
    public required int Connections { get; init; }

    /// <summary>Largest accepted payload in bytes.</summary>
    public required int MaxMessageBytes { get; init; }

    /// <summary>Handler time limit.</summary>
    public required TimeSpan HandlerTimeout { get; init; }

    /// <summary>Idle read timeout.</summary>
    public required TimeSpan IdleReadTimeout { get; init; }

    /// <summary>Client connect timeout.</summary>
    public required TimeSpan ConnectTimeout { get; init; }

    /// <summary>Client write timeout.</summary>
    public required TimeSpan SendTimeout { get; init; }

    /// <summary>Client ACK timeout.</summary>
    public required TimeSpan AckTimeout { get; init; }

    /// <summary>Client retry limit.</summary>
    public required int MaxRetries { get; init; }

    /// <inheritdoc cref="Describe"/>
    public override string ToString() => Describe();

    /// <summary>One line listing the effective values, for the startup log. It contains configuration only, never message data.</summary>
    public string Describe() => string.Create(
        CultureInfo.InvariantCulture,
        $"Preset={PresetName} Endpoint={(Endpoint is { } e ? e.ToString() : "none")} Listen={(Listen is { } l ? l.ToString() : "none")} SendingApplication={SendingApplication ?? "any"} SendingFacility={SendingFacility ?? "any"} Transport={Transport} AllowedClientCertificates={AllowedClientCertificates.Count} AllowedRemoteNetworks={AllowedRemoteNetworks.Count} AckMode={AckMode} MllpRelease2={MllpRelease2} "
        + $"Parser={Parser} Store={Store} Encoding={Encoding} PartitionKey={PartitionKey} Connections={Connections} MaxMessageBytes={MaxMessageBytes} "
        + $"HandlerTimeout={HandlerTimeout} IdleReadTimeout={IdleReadTimeout} ConnectTimeout={ConnectTimeout} AckTimeout={AckTimeout} SendTimeout={SendTimeout} MaxRetries={MaxRetries}");
}
