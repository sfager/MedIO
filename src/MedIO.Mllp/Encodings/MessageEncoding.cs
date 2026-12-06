namespace MedIO.Mllp;

/// <summary>Character encoding of HL7 messages, used when MSH-18 is blank.</summary>
public enum MessageEncoding
{
    /// <summary>UTF-8 (HL7 <c>UNICODE UTF-8</c>).</summary>
    Utf8,

    /// <summary>7-bit ASCII.</summary>
    Ascii,

    /// <summary>ISO-8859-1 / Latin-1 (HL7 <c>8859/1</c>).</summary>
    Iso88591,

    /// <summary>Windows-1252. It has no standard MSH-18 value, so it can only be set per feed.</summary>
    Windows1252,
}
