using MedIO.Mllp.Parsers.NHapi;
using MedIO.Mllp.Parsing;
using NHapi.Base.Model;

namespace MedIO.Mllp.Tests.Parsing;

[TestFixture]
public class NHapiParserTests
{
    private const string Adt =
        "MSH|^~\\&|LABAPP|LABFAC|MEDIO|HOSP|20260101120000||ADT^A01^ADT_A01|CTRL-9|P|2.5.1\r"
        + "EVN|A01|20260101120000\r"
        + "PID|1||PAT-0001^^^HOSP^MR||TESTPATIENT^SYNTHETIC\r"
        + "PV1|1|I|WARD^1^1\r";

    [Test]
    public void ParseHeader_ReadsTheSameFieldsAsTheBuiltInParser()
    {
        var expected = new MshOnlyParser().ParseHeader(Adt);

        var header = new NHapiParser().ParseHeader(Adt);

        Assert.That(header, Is.EqualTo(expected));
    }

    [Test]
    public void Parse_ValidAdt_ReturnsAVersionSpecificNHapiModel()
    {
        var parsed = new NHapiParser().Parse(Adt);

        Assert.That(parsed, Is.InstanceOf<NHapi.Model.V251.Message.ADT_A01>());
    }

    [Test]
    public void Parse_ModelExposesFieldsToHandlers()
    {
        var message = (NHapi.Model.V251.Message.ADT_A01)new NHapiParser().Parse(Adt)!;

        Assert.That(message.PID.GetPatientIdentifierList(0).IDNumber.Value, Is.EqualTo("PAT-0001"));
    }

    [Test]
    public void Parse_Version231_UsesTheMatchingModel()
    {
        var text = Adt.Replace("|2.5.1", "|2.3.1", StringComparison.Ordinal);

        Assert.That(new NHapiParser().Parse(text), Is.InstanceOf<NHapi.Model.V231.Message.ADT_A01>());
    }

    [Test]
    public void Parse_NotHl7_ThrowsAParseExceptionWithoutQuotingTheContent()
    {
        var ex = Assert.Throws<Hl7ParseException>(() => new NHapiParser().Parse("MSH|^~\\&|A|B|C|D|2026||ZZZ^Z99|1|P|9.9\rPID|1||SECRET-ID-7\r"));

        Assert.Multiple(() =>
        {
            Assert.That(ex!.Message, Does.Not.Contain("SECRET-ID-7"));
            Assert.That(ex.InnerException, Is.Null);
        });
    }

    [Test]
    public void Parse_Null_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => new NHapiParser().Parse(null!));
    }

    [Test]
    public void Parse_ResultIsAnNHapiIMessage()
    {
        Assert.That(new NHapiParser().Parse(Adt), Is.InstanceOf<IMessage>());
    }
}
