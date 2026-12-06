namespace MedIO.Mllp.Parsing;

/// <summary>
/// The MSH fields the library needs, plus the partition keys from PID-3 and PV1-19.
/// Values are raw (not unescaped); absent fields are empty strings, except the partition keys, which are <see langword="null"/>.
/// </summary>
/// <remarks><see cref="ToString"/> leaves out the partition keys, which are patient identifiers (PHI).</remarks>
public sealed record Hl7Header
{
    /// <summary>MSH-1, the field separator (normally <c>|</c>).</summary>
    public char FieldSeparator { get; init; } = '|';

    /// <summary>MSH-2, the encoding characters (normally <c>^~\&amp;</c>): component, repetition, escape, sub-component.</summary>
    public string EncodingCharacters { get; init; } = @"^~\&";

    /// <summary>MSH-3, sending application.</summary>
    public string SendingApplication { get; init; } = string.Empty;

    /// <summary>MSH-4, sending facility.</summary>
    public string SendingFacility { get; init; } = string.Empty;

    /// <summary>MSH-5, receiving application.</summary>
    public string ReceivingApplication { get; init; } = string.Empty;

    /// <summary>MSH-6, receiving facility.</summary>
    public string ReceivingFacility { get; init; } = string.Empty;

    /// <summary>MSH-9, message type (for example <c>ADT^A01^ADT_A01</c>).</summary>
    public string MessageType { get; init; } = string.Empty;

    /// <summary>MSH-10, message control ID; the ACK's MSA-2 echoes it.</summary>
    public string ControlId { get; init; } = string.Empty;

    /// <summary>MSH-11, processing ID.</summary>
    public string ProcessingId { get; init; } = string.Empty;

    /// <summary>MSH-12, version ID.</summary>
    public string Version { get; init; } = string.Empty;

    /// <summary>MSH-15, accept acknowledgment type (enhanced mode).</summary>
    public string AcceptAcknowledgmentType { get; init; } = string.Empty;

    /// <summary>MSH-16, application acknowledgment type (enhanced mode).</summary>
    public string ApplicationAcknowledgmentType { get; init; } = string.Empty;

    /// <summary>MSH-18, character set.</summary>
    public string CharacterSet { get; init; } = string.Empty;

    /// <summary>PID-3, patient identifier (first repetition, ID number component), or <see langword="null"/>.</summary>
    public string? PatientId { get; init; }

    /// <summary>PV1-19, visit number (first repetition, ID number component), or <see langword="null"/>.</summary>
    public string? VisitNumber { get; init; }

    /// <summary>The message code, the first component of <see cref="MessageType"/> (for example <c>ADT</c>).</summary>
    public string MessageCode => MessageTypeComponent(0);

    /// <summary>The trigger event, the second component of <see cref="MessageType"/> (for example <c>A01</c>), or empty.</summary>
    public string TriggerEvent => MessageTypeComponent(1);

    private char ComponentSeparator => EncodingCharacters.Length > 0 ? EncodingCharacters[0] : '^';

    private string MessageTypeComponent(int index)
    {
        var parts = MessageType.Split(ComponentSeparator);
        return index < parts.Length ? parts[index] : string.Empty;
    }

    /// <summary>Describes the header without patient identifiers.</summary>
    public override string ToString() =>
        $"Hl7Header {{ MessageType = {MessageType}, ControlId = {ControlId}, SendingApplication = {SendingApplication}, SendingFacility = {SendingFacility} }}";
}
