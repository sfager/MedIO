using MedIO.Mllp.Configuration;
using MedIO.Mllp.Encodings;

namespace MedIO.Mllp.Validation;

/// <summary>One synthetic message per preset. No real patient data.</summary>
internal static class Samples
{
    public sealed record PresetSample(string Preset, string MessageType, string[] Segments);

    public static readonly PresetSample[] All =
    [
        new(MllpPresets.Adt, "ADT^A01^ADT_A01", ["EVN|A01|20260101120000", "PID|1||{pid}^^^HOSP^MR||{name}", "PV1|1|I|WARD^101^1||||||||||||||||V-0001"]),
        new(MllpPresets.Orders, "ORM^O01^ORM_O01", ["PID|1||{pid}^^^HOSP^MR||{name}", "ORC|NW|ORD-1", "OBR|1|ORD-1||LAB^PANEL"]),
        new(MllpPresets.Results, "ORU^R01^ORU_R01", ["PID|1||{pid}^^^HOSP^MR||{name}", "OBR|1|ORD-1||LAB^PANEL", "OBX|1|ST|GLU^Glucose||5.4|mmol/L|||||F"]),
        new(MllpPresets.Scheduling, "SIU^S12^SIU_S12", ["SCH|1||||||ROUTINE|||30|MIN", "PID|1||{pid}^^^HOSP^MR||{name}"]),
        new(MllpPresets.Charges, "DFT^P03^DFT_P03", ["EVN|P03|20260101120000", "PID|1||{pid}^^^HOSP^MR||{name}", "PV1|1|O|CLINIC||||||||||||||||V-0002", "FT1|1|||20260101|20260101|CG|99213"]),
        new(MllpPresets.Immunizations, "VXU^V04^VXU_V04", ["PID|1||{pid}^^^HOSP^MR||{name}", "RXA|0|1|20260101||08^HEPB^CVX|0.5|mL"]),
        new(MllpPresets.MasterFiles, "MFN^M01^MFN_M01", ["MFI|STF||UPD|||NE", "MFE|MAD|||{pid}"]),
    ];

    /// <summary>A name that uses characters the encoding can carry, so each encoding is exercised with real non-ASCII bytes.</summary>
    public static string NameFor(MessageEncoding e) => e switch
    {
        MessageEncoding.Utf8 => "TESTMÜLLER^ZOË€",
        MessageEncoding.Iso88591 => "TESTMÜLLER^ZOË",
        MessageEncoding.Windows1252 => "TESTMÜLLER^ZOË€",
        _ => "TESTMULLER^ZOE",
    };

    public static string Msh18(MessageEncoding e) => e switch
    {
        MessageEncoding.Utf8 => "UNICODE UTF-8",
        MessageEncoding.Iso88591 => "8859/1",
        MessageEncoding.Ascii => "ASCII",
        _ => string.Empty, // Windows-1252 has no standard value; the feed setting carries it
    };

    public static string Build(PresetSample sample, MessageEncoding e, string controlId, string pid = "PAT-0001")
    {
        var msh = $@"MSH|^~\&|MIRTHAPP|MIRTHFAC|MEDIO|HOSP|20260101120000||{sample.MessageType}|{controlId}|P|2.5.1||||||{Msh18(e)}";
        return msh + "\r" + string.Join("\r", sample.Segments).Replace("{pid}", pid).Replace("{name}", NameFor(e)) + "\r";
    }
}
