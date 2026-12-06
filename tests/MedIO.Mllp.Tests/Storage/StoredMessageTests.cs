using MedIO.Mllp.Storage;

namespace MedIO.Mllp.Tests.Storage;

[TestFixture]
public class StoredMessageTests
{
    private static StoredMessage Message(string app = "LAB", string facility = "MAIN", string id = "ID-1", string partner = "P") => new()
    {
        Partner = partner,
        Feed = "Results",
        SenderApplication = app,
        SenderFacility = facility,
        MessageType = "ORU^R01",
        ControlId = id,
        PartitionKey = "PAT-SECRET",
        Text = "MSH|^~\\&|LAB|MAIN\rPID|1||PAT-SECRET||DOE^JANE\r",
        ReceivedAt = DateTimeOffset.UtcNow,
    };

    [Test]
    public void DedupeKey_SameSenderAndControlId_IsEqualAcrossRetries()
    {
        var first = Message();
        var retry = Message() with { ReceivedAt = first.ReceivedAt.AddSeconds(30) };

        Assert.That(retry.DedupeKey, Is.EqualTo(first.DedupeKey));
    }

    [TestCase("OTHER", "MAIN", "ID-1", "P")]
    [TestCase("LAB", "OTHER", "ID-1", "P")]
    [TestCase("LAB", "MAIN", "ID-2", "P")]
    [TestCase("LAB", "MAIN", "ID-1", "Q")]
    public void DedupeKey_AnyPartDiffers_DiffersToo(string app, string facility, string id, string partner)
    {
        Assert.That(Message(app, facility, id, partner).DedupeKey, Is.Not.EqualTo(Message().DedupeKey));
    }

    [Test]
    public void DedupeKey_SameCharactersSplitDifferentlyAcrossFields_DoNotCollide()
    {
        Assert.That(Message("A", "BC", "1").DedupeKey, Is.Not.EqualTo(Message("AB", "C", "1").DedupeKey));
    }

    [Test]
    public void ToString_OmitsTheBodyAndThePartitionKey()
    {
        var text = Message().ToString();

        Assert.That(text, Does.Not.Contain("SECRET").And.Not.Contain("DOE").And.Contain("ID-1"));
    }
}
