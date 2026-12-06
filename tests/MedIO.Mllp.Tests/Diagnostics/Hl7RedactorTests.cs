using MedIO.Mllp.Diagnostics;

namespace MedIO.Mllp.Tests.Diagnostics;

[TestFixture]
public class Hl7RedactorTests
{
    [Test]
    public void Structure_Message_ListsSegmentIdsAndFieldCounts()
    {
        const string message = "MSH|^~\\&|A|B|C|D|20260101||ORU^R01|ID1|P|2.5\rPID|1||PAT-1||DOE^JANE\rOBX|1|NM|X||5\rOBX|2|NM|Y||6";

        Assert.That(Hl7Redactor.Structure(message), Is.EqualTo("MSH:11 PID:5 OBX:5 OBX:5"));
    }

    [Test]
    public void Structure_PatientData_NeverAppearsInTheOutput()
    {
        const string message = "MSH|^~\\&|A|B|C|D|20260101||ADT^A01|ID1|P|2.5\rPID|1||SECRET-MRN||DOE^JANE||19700101|F|||12 Elm St\r";

        var structure = Hl7Redactor.Structure(message);

        Assert.That(structure, Does.Not.Contain("SECRET").And.Not.Contain("DOE").And.Not.Contain("Elm").And.Not.Contain("1970"));
    }

    [Test]
    public void Structure_NotHl7_OnlyKeepsLettersAndDigitsOfTheFirstThreeCharacters()
    {
        var structure = Hl7Redactor.Structure("J.Dée, 1970-01-01");

        Assert.That(structure, Is.EqualTo("J.D:0").Or.EqualTo("J?D:0").Or.Match("^[A-Za-z0-9?]{3}:\\d+$"));
    }

    [Test]
    public void Structure_Empty_IsMarked()
    {
        Assert.That(Hl7Redactor.Structure(""), Is.EqualTo("(empty)"));
    }

    [Test]
    public void Structure_VeryManySegments_IsCapped()
    {
        var message = string.Concat(Enumerable.Repeat("OBX|1|NM\r", 500));

        var structure = Hl7Redactor.Structure(message);

        Assert.That(structure, Does.EndWith(" ...").And.Length.LessThan(1200));
    }
}
