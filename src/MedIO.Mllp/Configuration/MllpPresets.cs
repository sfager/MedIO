namespace MedIO.Mllp.Configuration;

/// <summary>The names of the built-in feed presets (see <c>docs/design.md</c>, Feed configuration &amp; presets).</summary>
public static class MllpPresets
{
    /// <summary>ADT; one connection because merges span two patient IDs.</summary>
    public const string Adt = "Adt";

    /// <summary>ORM and OML orders.</summary>
    public const string Orders = "Orders";

    /// <summary>ORU results.</summary>
    public const string Results = "Results";

    /// <summary>SIU scheduling.</summary>
    public const string Scheduling = "Scheduling";

    /// <summary>DFT charges, ordered per visit.</summary>
    public const string Charges = "Charges";

    /// <summary>VXU immunizations.</summary>
    public const string Immunizations = "Immunizations";

    /// <summary>MFN master files; strict order, one connection.</summary>
    public const string MasterFiles = "MasterFiles";

    /// <summary>Any message type; a conservative starting point, and the default for feeds that name no preset.</summary>
    public const string Custom = "Custom";

    internal static IReadOnlyDictionary<string, MllpPresetOptions> BuiltIn { get; } = new Dictionary<string, MllpPresetOptions>(StringComparer.OrdinalIgnoreCase)
    {
        [Adt] = Preset(1, PartitionKeyField.Pid3, "ADT^*"),
        [Orders] = Preset(2, PartitionKeyField.Pid3, "ORM", "OML"),
        [Results] = Preset(2, PartitionKeyField.Pid3, "ORU"),
        [Scheduling] = Preset(2, PartitionKeyField.Pid3, "SIU"),
        [Charges] = Preset(2, PartitionKeyField.Pv119, "DFT"),
        [Immunizations] = Preset(2, PartitionKeyField.Pid3, "VXU"),
        [MasterFiles] = Preset(1, PartitionKeyField.None, "MFN"),
        [Custom] = Preset(1, null, "*"),
    };

    private static MllpPresetOptions Preset(int connections, PartitionKeyField? partitionKey, params string[] messageTypes)
    {
        // Every preset defaults to Store None, original ACKs and TLS; they are stated here so the table is explicit.
        var preset = new MllpPresetOptions
        {
            Store = "None",
            AckMode = MllpAckMode.Original,
            Transport = MllpTransport.Tls,
            Connections = connections,
            PartitionKey = partitionKey,
            MaxMessageBytes = 1024 * 1024,
        };
        preset.MessageTypes.AddRange(messageTypes);
        return preset;
    }
}
