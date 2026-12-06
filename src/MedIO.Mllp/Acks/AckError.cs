namespace MedIO.Mllp.Acks;

/// <summary>The reason carried in an ACK's ERR segment (ERR-3, table HL70357).</summary>
/// <param name="Code">HL7 error code, for example <c>207</c>.</param>
/// <param name="Text">Short description. It is sent to the partner, so it must never contain PHI or message content.</param>
internal readonly record struct AckError(string Code, string Text)
{
    /// <summary>101: a required field is missing.</summary>
    public static AckError RequiredFieldMissing { get; } = new("101", "Required field missing");

    /// <summary>200: the message type is not handled by any feed.</summary>
    public static AckError UnsupportedMessageType { get; } = new("200", "Unsupported message type");

    /// <summary>102: the bytes do not decode with the declared or configured character set.</summary>
    public static AckError UnsupportedEncoding { get; } = new("102", "Unsupported or invalid character encoding");

    /// <summary>207: the handler failed or timed out.</summary>
    public static AckError ApplicationInternalError { get; } = new("207", "Application internal error");
}
