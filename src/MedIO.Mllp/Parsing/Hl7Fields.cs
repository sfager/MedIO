namespace MedIO.Mllp.Parsing;

/// <summary>Allocation-free helpers for walking HL7 v2 segments and fields.</summary>
internal static class Hl7Fields
{
    /// <summary>Takes the next non-empty segment, splitting on CR, LF or CRLF.</summary>
    public static bool TryTakeSegment(ref ReadOnlySpan<char> remaining, out ReadOnlySpan<char> segment)
    {
        while (!remaining.IsEmpty)
        {
            var end = remaining.IndexOfAny('\r', '\n');
            if (end < 0)
            {
                segment = remaining;
                remaining = default;
            }
            else
            {
                segment = remaining[..end];
                remaining = remaining[(end + 1)..];
            }

            if (!segment.IsEmpty)
            {
                return true;
            }
        }

        segment = default;
        return false;
    }

    /// <summary>Returns the field at <paramref name="index"/> (0 is the segment ID), or empty when the segment is shorter.</summary>
    public static ReadOnlySpan<char> Field(ReadOnlySpan<char> segment, char separator, int index)
    {
        var rest = segment;
        for (var i = 0; i < index; i++)
        {
            var next = rest.IndexOf(separator);
            if (next < 0)
            {
                return default;
            }

            rest = rest[(next + 1)..];
        }

        var end = rest.IndexOf(separator);
        return end < 0 ? rest : rest[..end];
    }

    /// <summary>Returns the first component of the first repetition of <paramref name="field"/>.</summary>
    public static ReadOnlySpan<char> FirstValue(ReadOnlySpan<char> field, char repetitionSeparator, char componentSeparator)
    {
        var repetition = field.IndexOf(repetitionSeparator);
        if (repetition >= 0)
        {
            field = field[..repetition];
        }

        var component = field.IndexOf(componentSeparator);
        return component >= 0 ? field[..component] : field;
    }
}
