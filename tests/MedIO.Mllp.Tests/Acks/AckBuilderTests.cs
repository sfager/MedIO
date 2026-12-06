using System.Text;
using MedIO.Mllp.Acks;
using MedIO.Mllp.Parsing;

namespace MedIO.Mllp.Tests.Acks;

[TestFixture]
public class AckBuilderTests
{
    private const string Enc = @"^~\&";

    private static readonly DateTimeOffset s_now = new(2026, 3, 5, 10, 15, 0, TimeSpan.Zero);

    private static Hl7Header Request(string msh18 = "8859/1", string version = "2.5.1", string msh10 = "CTRL-1") =>
        new MshOnlyParser().ParseHeader(
            $"MSH|{Enc}|SENDAPP|SENDFAC|RECVAPP|RECVFAC|20260101120000||ADT^A01^ADT_A01|{msh10}|P|{version}||||||{msh18}\rPID|1||SECRET-MRN\r");

    private static AckBuilder Builder() => new(new FakeTimeProvider(s_now), () => "ACKID1");

    private sealed class FakeTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Test]
    public void Build_Accept_ProducesSwappedMshAndMsa()
    {
        var ack = Builder().Build(Request(), AckCode.AA);

        Assert.That(
            ack,
            Is.EqualTo($"MSH|{Enc}|RECVAPP|RECVFAC|SENDAPP|SENDFAC|20260305101500+0000||ACK^A01^ACK|ACKID1|P|2.5.1||||||8859/1\rMSA|AA|CTRL-1\r"));
    }

    [TestCase(AckCode.AA, "AA")]
    [TestCase(AckCode.AE, "AE")]
    [TestCase(AckCode.AR, "AR")]
    public void Build_EachCode_PutsCodeInMsa1(AckCode code, string expected)
    {
        var error = code == AckCode.AA ? (AckError?)null : AckError.ApplicationInternalError;

        var ack = Builder().Build(Request(), code, error);

        Assert.That(ack.Split('\r')[1], Does.StartWith($"MSA|{expected}|"));
    }

    [Test]
    public void Build_AnyCode_Msa2EchoesRequestControlId()
    {
        var ack = Builder().Build(Request(msh10: "ORIG-77"), AckCode.AA);

        Assert.That(ack.Split('\r')[1], Is.EqualTo("MSA|AA|ORIG-77"));
    }

    [Test]
    public void Build_Ack_UsesNewControlIdInMsh10()
    {
        var ack = Builder().Build(Request(), AckCode.AA);
        var parsed = new MshOnlyParser().ParseHeader(ack);

        Assert.Multiple(() =>
        {
            Assert.That(parsed.ControlId, Is.EqualTo("ACKID1"));
            Assert.That(parsed.MessageCode, Is.EqualTo("ACK"));
        });
    }

    [Test]
    public void Build_DefaultControlIdFactory_ProducesUniqueIdsOfAtMostTwentyChars()
    {
        var builder = new AckBuilder();
        var ids = Enumerable.Range(0, 50)
            .Select(_ => new MshOnlyParser().ParseHeader(builder.Build(Request(), AckCode.AA)).ControlId)
            .ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(ids, Is.Unique);
            Assert.That(ids, Has.All.Length.InRange(1, 20));
        });
    }

    [Test]
    public void Build_Error_AddsErrSegmentWithCodeAndText()
    {
        var ack = Builder().Build(Request(), AckCode.AE, new AckError("207", "Application internal error"));

        var segments = ack.Split('\r');
        Assert.Multiple(() =>
        {
            Assert.That(segments[1], Is.EqualTo("MSA|AE|CTRL-1"));
            Assert.That(segments[2], Is.EqualTo("ERR|||207^Application internal error^HL70357|E"));
        });
    }

    [Test]
    public void Build_Reject_AddsErrSegment()
    {
        var ack = Builder().Build(Request(), AckCode.AR, AckError.UnsupportedMessageType);

        Assert.That(ack.Split('\r')[2], Does.StartWith("ERR|||200^"));
    }

    [Test]
    public void Build_ErrorTextWithSeparators_EscapesThem()
    {
        var ack = Builder().Build(Request(), AckCode.AE, new AckError("207", @"a|b^c~d\e&f"));

        Assert.That(ack.Split('\r')[2], Does.Contain(@"a\F\b\S\c\R\d\E\e\T\f"));
    }

    [Test]
    public void Build_ErrorTextWithLineBreaksAndFramingBytes_ReplacesThemWithSpaces()
    {
        var ack = Builder().Build(Request(), AckCode.AE, new AckError("207", "line1\r\nline2\u000Bx\u001Cy"));

        Assert.Multiple(() =>
        {
            Assert.That(ack.Split('\r'), Has.Length.EqualTo(4)); // MSH, MSA, ERR, trailing empty
            Assert.That(ack, Does.Contain("line1  line2 x y"));
        });
    }

    [Test]
    public void Build_NonDefaultSeparators_UsesRequestSeparators()
    {
        var request = new MshOnlyParser().ParseHeader("MSH#@!$%#APP#FAC#R#F#2026##ADT@A01#C9#P#2.3\r");

        var ack = Builder().Build(request, AckCode.AE, new AckError("207", "x#y"));

        var segments = ack.Split('\r');
        Assert.Multiple(() =>
        {
            Assert.That(segments[0], Does.StartWith("MSH#@!$%#R#F#APP#FAC#"));
            Assert.That(segments[0], Does.Contain("#ACK@A01@ACK#"));
            Assert.That(segments[1], Is.EqualTo("MSA#AE#C9"));
            Assert.That(segments[2], Is.EqualTo("ERR###207@x$F$y@HL70357#E"));
        });
    }

    [Test]
    public void Build_RequestWithoutCharacterSet_LeavesMsh18Empty()
    {
        var ack = Builder().Build(Request(msh18: ""), AckCode.AA);

        Assert.That(ack.Split('\r')[0], Does.EndWith("|P|2.5.1"));
    }

    [Test]
    public void Build_RequestWithoutTriggerEvent_UsesPlainAckMessageType()
    {
        var request = new MshOnlyParser().ParseHeader($"MSH|{Enc}|A|B|C|D|2026||ACK|X1|P|2.5\r");

        var ack = Builder().Build(request, AckCode.AA);

        Assert.That(ack.Split('\r')[0], Does.Contain("||ACK|ACKID1|"));
    }

    [Test]
    public void Build_RequestWithoutControlId_LeavesMsa2Empty()
    {
        var ack = Builder().Build(Request(msh10: ""), AckCode.AR, AckError.RequiredFieldMissing);

        Assert.That(ack.Split('\r')[1], Is.EqualTo("MSA|AR"));
    }

    [Test]
    public void Build_AcceptWithError_Throws()
    {
        Assert.Throws<ArgumentException>(() => Builder().Build(Request(), AckCode.AA, AckError.ApplicationInternalError));
    }

    [TestCase(AckCode.AE)]
    [TestCase(AckCode.AR)]
    public void Build_FailureWithoutError_Throws(AckCode code)
    {
        Assert.Throws<ArgumentException>(() => Builder().Build(Request(), code));
    }

    [Test]
    public void Build_CommitAccept_HasCaAndNoError()
    {
        var ack = Builder().Build(Request(), AckCode.CA);

        Assert.That(ack, Does.Contain("MSA|CA|CTRL-1").And.Not.Contain("ERR|"));
    }

    [Test]
    [TestCase(AckCode.CE)]
    [TestCase(AckCode.CR)]
    public void Build_CommitErrorOrReject_HasTheCodeAndAnErrSegment(AckCode code)
    {
        var ack = Builder().Build(Request(), code, AckError.ApplicationInternalError);

        Assert.That(ack, Does.Contain($"MSA|{code}|CTRL-1").And.Contain("ERR|"));
    }

    [Test]
    public void Build_CommitAcceptWithAnError_Throws()
    {
        Assert.Throws<ArgumentException>(() => Builder().Build(Request(), AckCode.CA, AckError.ApplicationInternalError));
    }

    [Test]
    [TestCase(AckCode.CE)]
    [TestCase(AckCode.CR)]
    public void Build_CommitErrorOrRejectWithoutAnError_Throws(AckCode code)
    {
        Assert.Throws<ArgumentException>(() => Builder().Build(Request(), code));
    }

    [Test]
    public void Build_UndefinedCode_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Builder().Build(Request(), (AckCode)42));
    }

    [Test]
    public void BuildBytes_Iso88591_EncodesAccentedErrorTextAsSingleByte()
    {
        var bytes = Builder().BuildBytes(Request(), AckCode.AE, Encoding.Latin1, new AckError("207", "café"));

        Assert.That(bytes, Does.Contain((byte)0xE9));
    }

    [Test]
    public void BuildBytes_Utf8_EncodesAccentedErrorTextAsTwoBytes()
    {
        var bytes = Builder().BuildBytes(Request(), AckCode.AE, new UTF8Encoding(false), new AckError("207", "café"));

        Assert.Multiple(() =>
        {
            Assert.That(bytes, Does.Contain((byte)0xC3));
            Assert.That(bytes, Does.Not.Contain((byte)0xE9));
        });
    }

    [Test]
    public void BuildBytes_AsciiEncodingWithAccentedText_ReplacesUnmappableCharacter()
    {
        var bytes = Builder().BuildBytes(Request(), AckCode.AE, Encoding.ASCII, new AckError("207", "café"));

        Assert.That(Encoding.ASCII.GetString(bytes), Does.Contain("caf?"));
    }
}
