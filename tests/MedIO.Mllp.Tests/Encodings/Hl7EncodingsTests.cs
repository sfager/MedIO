using System.Text;
using MedIO.Mllp.Encodings;

namespace MedIO.Mllp.Tests.Encodings;

[TestFixture]
public class Hl7EncodingsTests
{
    private static byte[] Msh(string msh18, string fieldSeparator = "|", string encodingCharacters = @"^~\&")
    {
        // MSH-1 .. MSH-17 are filled so MSH-18 lands in the right place.
        var s = fieldSeparator;
        var fields = new[]
        {
            "MSH", encodingCharacters, "APP", "FAC", "RAPP", "RFAC", "20260101120000", "", "ADT^A01", "CTRL1",
            "P", "2.5.1", "", "", "", "", "", msh18,
        };
        return Encoding.ASCII.GetBytes(string.Join(s, fields) + "\rPID|1\r");
    }

    [TestCase("ASCII", "ASCII")]
    [TestCase("8859/1", "8859/1")]
    [TestCase("UNICODE UTF-8", "UNICODE UTF-8")]
    [TestCase("", null)]
    public void ReadCharacterSet_Msh18Present_ReturnsValueOrNullWhenBlank(string msh18, string? expected)
    {
        var result = Hl7Encodings.ReadCharacterSet(Msh(msh18));

        Assert.That(result, Is.EqualTo(expected));
    }

    [Test]
    public void ReadCharacterSet_RepeatedValues_ReturnsFirstRepetition()
    {
        var result = Hl7Encodings.ReadCharacterSet(Msh("8859/1~ASCII"));

        Assert.That(result, Is.EqualTo("8859/1"));
    }

    [Test]
    public void ReadCharacterSet_NonDefaultSeparators_UsesThem()
    {
        var result = Hl7Encodings.ReadCharacterSet(Msh("8859/1#ASCII", fieldSeparator: "!", encodingCharacters: "@#$%"));

        Assert.That(result, Is.EqualTo("8859/1"));
    }

    [Test]
    public void ReadCharacterSet_MshEndsBeforeField18_ReturnsNull()
    {
        var raw = Encoding.ASCII.GetBytes("MSH|^~" + "\\" + "&|APP|FAC|R|F|2026||ADT^A01|C1|P|2.5\rPID|1|2|3|4|5|6|7|8|9|10|11|12|13|14|15|16|17|18\r");

        var result = Hl7Encodings.ReadCharacterSet(raw);

        Assert.That(result, Is.Null);
    }

    [TestCase("")]
    [TestCase("PID|1|2")]
    [TestCase("MS")]
    public void ReadCharacterSet_NotAnMshSegment_ReturnsNull(string text)
    {
        var result = Hl7Encodings.ReadCharacterSet(Encoding.ASCII.GetBytes(text));

        Assert.That(result, Is.Null);
    }

    [TestCase("UNICODE UTF-8", MessageEncoding.Ascii, 65001)]
    [TestCase("unicode utf-8", MessageEncoding.Ascii, 65001)]
    [TestCase("ASCII", MessageEncoding.Utf8, 20127)]
    [TestCase("8859/1", MessageEncoding.Utf8, 28591)]
    public void TryResolve_KnownMsh18_WinsOverFeedFallback(string msh18, MessageEncoding fallback, int expectedCodePage)
    {
        var ok = Hl7Encodings.TryResolve(Msh(msh18), fallback, out var encoding);

        Assert.Multiple(() =>
        {
            Assert.That(ok, Is.True);
            Assert.That(encoding.CodePage, Is.EqualTo(expectedCodePage));
        });
    }

    [TestCase(MessageEncoding.Utf8, 65001)]
    [TestCase(MessageEncoding.Ascii, 20127)]
    [TestCase(MessageEncoding.Iso88591, 28591)]
    [TestCase(MessageEncoding.Windows1252, 1252)]
    public void TryResolve_BlankMsh18_UsesFeedEncoding(MessageEncoding fallback, int expectedCodePage)
    {
        var ok = Hl7Encodings.TryResolve(Msh(""), fallback, out var encoding);

        Assert.Multiple(() =>
        {
            Assert.That(ok, Is.True);
            Assert.That(encoding.CodePage, Is.EqualTo(expectedCodePage));
        });
    }

    [TestCase("8859/15")]
    [TestCase("UNICODE UTF-16")]
    [TestCase("nonsense")]
    public void TryResolve_UnsupportedMsh18_ReturnsFalse(string msh18)
    {
        var ok = Hl7Encodings.TryResolve(Msh(msh18), MessageEncoding.Utf8, out _);

        Assert.That(ok, Is.False);
    }

    [Test]
    public void Get_Windows1252_DecodesEuroSignWithoutHostRegistration()
    {
        var encoding = Hl7Encodings.Get(MessageEncoding.Windows1252);

        Assert.That(encoding.GetString([0x80]), Is.EqualTo("€"));
    }

    [Test]
    public void Get_Iso88591_DecodesAccentedLetter()
    {
        var encoding = Hl7Encodings.Get(MessageEncoding.Iso88591);

        Assert.That(encoding.GetString([0xE9]), Is.EqualTo("é"));
    }

    [Test]
    public void Get_Utf8_RoundTripsNonAsciiText()
    {
        var encoding = Hl7Encodings.Get(MessageEncoding.Utf8);

        Assert.That(encoding.GetString(encoding.GetBytes("Zoë 中")), Is.EqualTo("Zoë 中"));
    }

    [TestCase(MessageEncoding.Utf8)]
    [TestCase(MessageEncoding.Ascii)]
    public void Get_InvalidBytes_ThrowsInsteadOfSilentlyCorruptingText(MessageEncoding kind)
    {
        var encoding = Hl7Encodings.Get(kind);

        Assert.Throws<DecoderFallbackException>(() => encoding.GetString([0x41, 0xFF, 0x42]));
    }

    [Test]
    public void Get_UnrepresentableCharacter_EncodesAsQuestionMarkInsteadOfThrowing()
    {
        var encoding = Hl7Encodings.Get(MessageEncoding.Ascii);

        Assert.That(encoding.GetBytes("aéb"), Is.EqualTo("a?b"u8.ToArray()));
    }

    [Test]
    public void Strict_UnrepresentableCharacter_ThrowsInsteadOfReplacing()
    {
        var strict = Hl7Encodings.Strict(Hl7Encodings.Get(MessageEncoding.Ascii));

        Assert.Throws<EncoderFallbackException>(() => strict.GetBytes("café"));
    }

    [Test]
    public void Strict_Utf8_RoundTripsAndDoesNotChangeTheSharedInstance()
    {
        var shared = Hl7Encodings.Get(MessageEncoding.Ascii);
        _ = Hl7Encodings.Strict(shared);

        Assert.That(shared.GetBytes("café"), Is.EqualTo("caf?"u8.ToArray()));
    }

    [Test]
    public void Get_UndefinedValue_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Hl7Encodings.Get((MessageEncoding)99));
    }
}
