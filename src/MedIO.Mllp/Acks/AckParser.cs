using MedIO.Mllp.Parsing;

namespace MedIO.Mllp.Acks;

/// <summary>Reads MSA-1 and MSA-2 from an ACK.</summary>
internal static class AckParser
{
    public static bool TryParse(ReadOnlySpan<char> ack, out AckCode code, out string controlId)
    {
        code = default;
        controlId = string.Empty;
        if (ack.Length < 4 || !ack[..3].SequenceEqual("MSH") || ack[3] is '\r' or '\n')
        {
            return false;
        }

        var separator = ack[3];
        var remaining = ack;
        while (Hl7Fields.TryTakeSegment(ref remaining, out var segment))
        {
            if (segment.Length > 3 && segment[..3].SequenceEqual("MSA") && segment[3] == separator)
            {
                var codeText = Hl7Fields.Field(segment, separator, 1);
                if (!Enum.TryParse(codeText, ignoreCase: false, out AckCode parsed) || !Enum.IsDefined(parsed))
                {
                    return false;
                }

                code = parsed;
                controlId = Hl7Fields.Field(segment, separator, 2).ToString();
                return true;
            }
        }

        return false;
    }
}
