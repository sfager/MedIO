namespace MedIO.Mllp.Configuration;

/// <summary>A feed: one stream of related messages from a partner, starting from a preset.</summary>
public sealed class MllpFeedOptions : MllpSettings
{
    /// <summary>Name of the preset this feed starts from (built-in or customer-defined). Default <c>Custom</c>.</summary>
    public string? Preset { get; set; }
}

/// <summary>A partner. Its settings apply to all its feeds unless a feed overrides them.</summary>
public sealed class MllpPartnerOptions : MllpSettings
{
    /// <summary>The partner's feeds by name.</summary>
    public Dictionary<string, MllpFeedOptions> Feeds { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>A named set of defaults for a kind of feed, plus the message types it carries.</summary>
public sealed class MllpPresetOptions : MllpSettings
{
    /// <summary>MSH-9 message types the preset covers, such as <c>ORU</c> or <c>ADT^*</c>. Empty means any (<c>*</c>).</summary>
    public List<string> MessageTypes { get; } = [];
}

/// <summary>Root options, bound from <c>MedIO:Mllp</c>.</summary>
public sealed class MllpOptions
{
    /// <summary>The configuration section the options bind from.</summary>
    public const string SectionName = "MedIO:Mllp";

    /// <summary>Server: concurrent connections accepted; more are closed immediately. Default 100.</summary>
    public int MaxConnections { get; set; } = 100;

    /// <summary>Server: how long in-flight handlers may finish on shutdown. Default 30 s.</summary>
    public TimeSpan ShutdownGracePeriod { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How often certificates are re-read from Key Vault. Default 1 h.</summary>
    public TimeSpan CertificateRefreshInterval { get; set; } = TimeSpan.FromHours(1);

    /// <summary>Client: first retry delay; it doubles per attempt, with jitter. Default 200 ms.</summary>
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromMilliseconds(200);

    /// <summary>Client: longest delay between retries. Default 10 s.</summary>
    public TimeSpan RetryMaxDelay { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Server: how long a message ID is remembered for duplicate detection. Default 10 min.</summary>
    public TimeSpan DedupeWindow { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Redacted debug logging: off by default, and time-limited when on.</summary>
    public MllpRedactedDebugOptions RedactedDebug { get; } = new();

    /// <summary>Customer-defined presets by name. They cannot reuse a built-in preset's name.</summary>
    public Dictionary<string, MllpPresetOptions> Presets { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Partners by name.</summary>
    public Dictionary<string, MllpPartnerOptions> Partners { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Opt-in, time-limited debug logging that shows message structure (segment IDs and field counts) but never field values.</summary>
public sealed class MllpRedactedDebugOptions
{
    /// <summary>The longest <see cref="Duration"/> allowed.</summary>
    public static readonly TimeSpan MaxDuration = TimeSpan.FromHours(24);

    /// <summary>Turns the mode on. Default off. Debug-level logging for <c>MedIO.Mllp</c> must also be enabled to see anything.</summary>
    public bool Enabled { get; set; }

    /// <summary>How long after the host starts the mode stays on, then it ends by itself. Default 15 min, at most 24 h.</summary>
    public TimeSpan Duration { get; set; } = TimeSpan.FromMinutes(15);
}
