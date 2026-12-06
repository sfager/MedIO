using System.Text;

namespace MedIO.Mllp.Encodings;

/// <summary>Picks the character encoding of an HL7 message from MSH-18, falling back to the feed's setting.</summary>
internal static class Hl7Encodings
{
    private const byte Cr = 0x0D;
    private const byte Lf = 0x0A;
    private const int Msh18FieldIndex = 17; // MSH-18 is the 18th field when MSH is split on the field separator.

    private static readonly Encoding[] s_encodings = CreateEncodings();

    /// <summary>The decoding is strict (invalid bytes throw) so text is never silently corrupted; encoding replaces unmappable characters.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="encoding"/> is not a defined value.</exception>
    public static Encoding Get(MessageEncoding encoding) =>
        (uint)encoding < (uint)s_encodings.Length
            ? s_encodings[(int)encoding]
            : throw new ArgumentOutOfRangeException(nameof(encoding));

    /// <summary>
    /// Chooses the encoding for <paramref name="rawMessage"/>: MSH-18 when set, otherwise <paramref name="fallback"/>.
    /// </summary>
    /// <returns><see langword="false"/> when MSH-18 names an encoding this library does not support.</returns>
    public static bool TryResolve(ReadOnlySpan<byte> rawMessage, MessageEncoding fallback, out Encoding encoding)
    {
        return TryMap(ReadCharacterSet(rawMessage), fallback, out encoding);
    }

    /// <summary>A copy of <paramref name="encoding"/> that throws on characters it cannot represent, for messages we send: they must never be silently altered.</summary>
    public static Encoding Strict(Encoding encoding)
    {
        var strict = (Encoding)encoding.Clone();
        strict.EncoderFallback = EncoderFallback.ExceptionFallback;
        return strict;
    }

    /// <summary>Maps an MSH-18 value (or blank) to an encoding, falling back to <paramref name="fallback"/> when blank.</summary>
    /// <returns><see langword="false"/> when the value names an unsupported encoding.</returns>
    public static bool TryMap(string? characterSet, MessageEncoding fallback, out Encoding encoding)
    {
        if (string.IsNullOrWhiteSpace(characterSet))
        {
            encoding = Get(fallback);
            return true;
        }

        var mapped = characterSet.Trim().ToUpperInvariant() switch
        {
            "UNICODE UTF-8" or "UTF-8" => (MessageEncoding?)MessageEncoding.Utf8,
            "ASCII" => MessageEncoding.Ascii,
            "8859/1" => MessageEncoding.Iso88591,
            _ => null,
        };

        if (mapped is null)
        {
            encoding = Get(fallback);
            return false;
        }

        encoding = Get(mapped.Value);
        return true;
    }

    /// <summary>
    /// Reads MSH-18 (first repetition) from the raw bytes. MSH is ASCII-safe in every supported encoding,
    /// so no decoding is needed first. Returns <see langword="null"/> when the field is absent or blank.
    /// </summary>
    public static string? ReadCharacterSet(ReadOnlySpan<byte> rawMessage)
    {
        if (rawMessage.Length < 4 || !rawMessage[..3].SequenceEqual("MSH"u8))
        {
            return null;
        }

        var end = rawMessage.IndexOfAny(Cr, Lf);
        var segment = end < 0 ? rawMessage : rawMessage[..end];
        var fieldSeparator = segment[3];

        // Fields after "MSH": index 0 is "" (MSH-1 is the separator itself), so MSH-n is index n - 1 for n >= 2.
        var rest = segment[4..];
        byte repetitionSeparator = (byte)'~';
        ReadOnlySpan<byte> field = default;
        var fieldIndex = 1; // MSH-2 is the first field after the separator that follows "MSH".
        while (true)
        {
            var next = rest.IndexOf(fieldSeparator);
            var current = next < 0 ? rest : rest[..next];
            if (fieldIndex == 1 && current.Length >= 2)
            {
                repetitionSeparator = current[1];
            }

            if (fieldIndex == Msh18FieldIndex)
            {
                field = current;
                break;
            }

            if (next < 0)
            {
                return null;
            }

            rest = rest[(next + 1)..];
            fieldIndex++;
        }

        var repetitionEnd = field.IndexOf(repetitionSeparator);
        if (repetitionEnd >= 0)
        {
            field = field[..repetitionEnd];
        }

        return field.IsEmpty ? null : Encoding.ASCII.GetString(field);
    }

    private static Encoding[] CreateEncodings()
    {
        // Windows-1252 lives in System.Text.Encoding.CodePages; registering the provider is idempotent.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoder = EncoderFallback.ReplacementFallback;
        var decoder = DecoderFallback.ExceptionFallback;
        var table = new Encoding[Enum.GetValues<MessageEncoding>().Length];
        table[(int)MessageEncoding.Utf8] = Encoding.GetEncoding(65001, encoder, decoder);
        table[(int)MessageEncoding.Ascii] = Encoding.GetEncoding(20127, encoder, decoder);
        table[(int)MessageEncoding.Iso88591] = Encoding.GetEncoding(28591, encoder, decoder);
        table[(int)MessageEncoding.Windows1252] = Encoding.GetEncoding(1252, encoder, decoder);
        return table;
    }
}
