using System.Text;
using MedIO.Mllp.Parsing;

namespace MedIO.Mllp.Diagnostics;

/// <summary>
/// Reduces an HL7 message to its shape for redacted debug logging: segment IDs and field counts, no field values.
/// Even a value that looks harmless (a name, an ID) stays out, so the result is safe to log without reading the message.
/// </summary>
internal static class Hl7Redactor
{
    private const int MaxSegments = 100;

    /// <summary>For example <c>MSH:12 PID:8 OBX:5 OBX:5</c>.</summary>
    public static string Structure(ReadOnlySpan<char> message)
    {
        var text = new StringBuilder();
        var remaining = message;
        var count = 0;
        while (Hl7Fields.TryTakeSegment(ref remaining, out var segment))
        {
            if (count++ == MaxSegments)
            {
                text.Append(" ...");
                break;
            }

            if (text.Length > 0)
            {
                text.Append(' ');
            }

            // Only letters and digits survive in the ID, in case the input is not HL7 at all.
            var id = segment.Length >= 3 ? segment[..3] : segment;
            foreach (var c in id)
            {
                text.Append(char.IsAsciiLetterOrDigit(c) ? c : '?');
            }

            var separator = segment.Length > 3 ? segment[3] : '|';
            text.Append(':').Append(segment.Count(separator));
        }

        return text.Length == 0 ? "(empty)" : text.ToString();
    }
}
