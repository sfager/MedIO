using MedIO.Mllp.Parsing;

namespace MedIO.Mllp.Tests.Parsing;

[TestFixture]
public class MshOnlyParserTests
{
    private const string Enc = @"^~\&";

    private static readonly MshOnlyParser Parser = new();

    private static string Message(
        string msh9 = "ADT^A01^ADT_A01",
        string msh10 = "CTRL-1",
        string msh15 = "AL",
        string msh16 = "NE",
        string msh18 = "8859/1",
        string pid3 = "12345^^^HOSP^MR",
        string pv119 = "V999",
        string terminator = "\r") =>
        $"MSH|{Enc}|SENDAPP|SENDFAC|RECVAPP|RECVFAC|20260101120000||{msh9}|{msh10}|P|2.5.1|||{msh15}|{msh16}||{msh18}{terminator}"
        + $"EVN|A01{terminator}"
        + $"PID|1||{pid3}||DOE^JANE{terminator}"
        + $"PV1|1|I|W^101^1||||||||||||||||{pv119}{terminator}";

    [Test]
    public void ParseHeader_TypicalMessage_ReadsMshFields()
    {
        var header = Parser.ParseHeader(Message());

        Assert.Multiple(() =>
        {
            Assert.That(header.SendingApplication, Is.EqualTo("SENDAPP"));
            Assert.That(header.SendingFacility, Is.EqualTo("SENDFAC"));
            Assert.That(header.ReceivingApplication, Is.EqualTo("RECVAPP"));
            Assert.That(header.ReceivingFacility, Is.EqualTo("RECVFAC"));
            Assert.That(header.MessageType, Is.EqualTo("ADT^A01^ADT_A01"));
            Assert.That(header.ControlId, Is.EqualTo("CTRL-1"));
            Assert.That(header.ProcessingId, Is.EqualTo("P"));
            Assert.That(header.Version, Is.EqualTo("2.5.1"));
            Assert.That(header.AcceptAcknowledgmentType, Is.EqualTo("AL"));
            Assert.That(header.ApplicationAcknowledgmentType, Is.EqualTo("NE"));
            Assert.That(header.CharacterSet, Is.EqualTo("8859/1"));
            Assert.That(header.FieldSeparator, Is.EqualTo('|'));
            Assert.That(header.EncodingCharacters, Is.EqualTo(Enc));
        });
    }

    [Test]
    public void ParseHeader_MessageType_SplitsCodeAndTriggerEvent()
    {
        var header = Parser.ParseHeader(Message(msh9: "ORU^R01^ORU_R01"));

        Assert.Multiple(() =>
        {
            Assert.That(header.MessageCode, Is.EqualTo("ORU"));
            Assert.That(header.TriggerEvent, Is.EqualTo("R01"));
        });
    }

    [Test]
    public void ParseHeader_MessageTypeWithoutTrigger_HasEmptyTriggerEvent()
    {
        var header = Parser.ParseHeader(Message(msh9: "ACK"));

        Assert.Multiple(() =>
        {
            Assert.That(header.MessageCode, Is.EqualTo("ACK"));
            Assert.That(header.TriggerEvent, Is.Empty);
        });
    }

    [Test]
    public void ParseHeader_PatientAndVisit_ReadsPid3AndPv119()
    {
        var header = Parser.ParseHeader(Message());

        Assert.Multiple(() =>
        {
            Assert.That(header.PatientId, Is.EqualTo("12345"));
            Assert.That(header.VisitNumber, Is.EqualTo("V999"));
        });
    }

    [Test]
    public void ParseHeader_RepeatedPid3_UsesFirstRepetitionIdNumber()
    {
        var header = Parser.ParseHeader(Message(pid3: "AAA^^^X~BBB^^^Y"));

        Assert.That(header.PatientId, Is.EqualTo("AAA"));
    }

    [Test]
    public void ParseHeader_NoPidOrPv1_LeavesKeysNull()
    {
        var header = Parser.ParseHeader(Message().Split('\r')[0] + "\r");

        Assert.Multiple(() =>
        {
            Assert.That(header.PatientId, Is.Null);
            Assert.That(header.VisitNumber, Is.Null);
        });
    }

    [Test]
    public void ParseHeader_EmptyPid3_LeavesPatientIdNull()
    {
        var header = Parser.ParseHeader(Message(pid3: ""));

        Assert.That(header.PatientId, Is.Null);
    }

    [Test]
    public void ParseHeader_MissingControlId_ReturnsEmptyControlId()
    {
        var header = Parser.ParseHeader(Message(msh10: ""));

        Assert.That(header.ControlId, Is.Empty);
    }

    [Test]
    public void ParseHeader_MshEndsEarly_MissingFieldsAreEmpty()
    {
        var header = Parser.ParseHeader($"MSH|{Enc}|APP|FAC|R|F|2026||ADT^A01|C1\r");

        Assert.Multiple(() =>
        {
            Assert.That(header.ControlId, Is.EqualTo("C1"));
            Assert.That(header.ProcessingId, Is.Empty);
            Assert.That(header.CharacterSet, Is.Empty);
        });
    }

    [Test]
    public void ParseHeader_LineFeedAndCrLfTerminators_ReadsSameFields()
    {
        var lf = Parser.ParseHeader(Message(terminator: "\n"));
        var crlf = Parser.ParseHeader(Message(terminator: "\r\n"));

        Assert.Multiple(() =>
        {
            Assert.That(lf.ControlId, Is.EqualTo("CTRL-1"));
            Assert.That(lf.PatientId, Is.EqualTo("12345"));
            Assert.That(crlf.ControlId, Is.EqualTo("CTRL-1"));
            Assert.That(crlf.VisitNumber, Is.EqualTo("V999"));
        });
    }

    [Test]
    public void ParseHeader_NonDefaultSeparators_UsesThem()
    {
        const string message = "MSH#@!$%#APP#FAC#R#F#2026##ADT@A01#C9#P#2.3\rPID#1##77!!!X\r";

        var header = Parser.ParseHeader(message);

        Assert.Multiple(() =>
        {
            Assert.That(header.FieldSeparator, Is.EqualTo('#'));
            Assert.That(header.MessageType, Is.EqualTo("ADT@A01"));
            Assert.That(header.MessageCode, Is.EqualTo("ADT"));
            Assert.That(header.ControlId, Is.EqualTo("C9"));
            Assert.That(header.PatientId, Is.EqualTo("77"));
        });
    }

    [TestCase("")]
    [TestCase("MS")]
    [TestCase("PID|1||2\r")]
    [TestCase("msh|^~&|x\r")]
    public void ParseHeader_NoMshSegment_ThrowsParseException(string message)
    {
        Assert.Throws<Hl7ParseException>(() => Parser.ParseHeader(message));
    }

    [Test]
    public void ParseHeader_NoMshSegment_ExceptionDoesNotContainMessageContent()
    {
        const string secret = "PID|1||SECRET-MRN-0042^^^H\r";

        var ex = Assert.Throws<Hl7ParseException>(() => Parser.ParseHeader(secret));

        Assert.That(ex!.Message, Does.Not.Contain("SECRET"));
    }

    [Test]
    public void ToString_Header_OmitsPatientIdentifiers()
    {
        var header = Parser.ParseHeader(Message(pid3: "SECRET-MRN", pv119: "SECRET-VISIT"));

        var text = header.ToString();

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Not.Contain("SECRET"));
            Assert.That(text, Does.Contain("CTRL-1"));
            Assert.That(text, Does.Contain("ADT^A01^ADT_A01"));
        });
    }

    [Test]
    public void Parse_AnyMessage_ReturnsNullBecauseNoFullModelIsBuilt()
    {
        var model = Parser.Parse(Message());

        Assert.That(model, Is.Null);
    }
}
