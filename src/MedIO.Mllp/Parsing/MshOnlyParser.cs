namespace MedIO.Mllp.Parsing;

/// <summary>
/// The built-in parser. It reads MSH, plus PID-3 and PV1-19 for partition keys, and builds no full message model.
/// Segments may end in CR, LF or CRLF.
/// </summary>
public sealed class MshOnlyParser : IHl7Parser
{
    private const int PatientIdSegmentField = 3;
    private const int VisitNumberSegmentField = 19;

    /// <inheritdoc />
    public Hl7Header ParseHeader(ReadOnlySpan<char> message)
    {
        if (message.Length < 4 || !message[..3].SequenceEqual("MSH") || message[3] is '\r' or '\n')
        {
            throw new Hl7ParseException("The message does not start with an MSH segment.");
        }

        var separator = message[3];
        var remaining = message;
        Hl7Fields.TryTakeSegment(ref remaining, out var msh);


        var encodingCharacters = Msh(msh, separator, 2);
        if (encodingCharacters.Length == 0)
        {
            encodingCharacters = @"^~\&";
        }

        var componentSeparator = encodingCharacters[0];
        var repetitionSeparator = encodingCharacters.Length > 1 ? encodingCharacters[1] : '~';

        string? patientId = null;
        string? visitNumber = null;
        while (Hl7Fields.TryTakeSegment(ref remaining, out var segment))
        {
            if (patientId is null && IsSegment(segment, "PID", separator))
            {
                patientId = Key(segment, PatientIdSegmentField);
            }
            else if (visitNumber is null && IsSegment(segment, "PV1", separator))
            {
                visitNumber = Key(segment, VisitNumberSegmentField);
            }

            if (patientId is not null && visitNumber is not null)
            {
                break;
            }
        }

        return new Hl7Header
        {
            FieldSeparator = separator,
            EncodingCharacters = encodingCharacters,
            SendingApplication = Msh(msh, separator, 3),
            SendingFacility = Msh(msh, separator, 4),
            ReceivingApplication = Msh(msh, separator, 5),
            ReceivingFacility = Msh(msh, separator, 6),
            MessageType = Msh(msh, separator, 9),
            ControlId = Msh(msh, separator, 10),
            ProcessingId = Msh(msh, separator, 11),
            Version = Msh(msh, separator, 12),
            AcceptAcknowledgmentType = Msh(msh, separator, 15),
            ApplicationAcknowledgmentType = Msh(msh, separator, 16),
            CharacterSet = Msh(msh, separator, 18),
            PatientId = patientId,
            VisitNumber = visitNumber,
        };

        string? Key(ReadOnlySpan<char> segment, int fieldIndex)
        {
            var value = Hl7Fields.FirstValue(Hl7Fields.Field(segment, separator, fieldIndex), repetitionSeparator, componentSeparator);
            return value.IsEmpty ? null : value.ToString();
        }
    }

    /// <inheritdoc />
    /// <returns>Always <see langword="null"/>: this parser builds no full model.</returns>
    public object? Parse(string message) => null;

    // After splitting MSH on the separator, index 0 is "MSH" and MSH-n (n >= 2) is index n - 1.
    private static string Msh(ReadOnlySpan<char> msh, char separator, int n) =>
        Hl7Fields.Field(msh, separator, n - 1).ToString();

    private static bool IsSegment(ReadOnlySpan<char> segment, string id, char separator) =>
        segment.Length > 3 && segment[..3].SequenceEqual(id) && segment[3] == separator;
}
