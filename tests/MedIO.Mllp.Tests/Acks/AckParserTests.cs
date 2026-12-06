using MedIO.Mllp.Acks;

namespace MedIO.Mllp.Tests.Acks;

[TestFixture]
public class AckParserTests
{
    private const string Enc = @"^~\&";

    [TestCase("AA", AckCode.AA)]
    [TestCase("AE", AckCode.AE)]
    [TestCase("AR", AckCode.AR)]
    [TestCase("CA", AckCode.CA)]
    [TestCase("CE", AckCode.CE)]
    [TestCase("CR", AckCode.CR)]
    public void TryParse_AckWithCode_ReturnsCodeAndControlId(string text, AckCode expected)
    {
        var ack = $"MSH|{Enc}|R|F|S|F|2026||ACK^A01|X9|P|2.5\rMSA|{text}|CTRL-7\r";

        var ok = AckParser.TryParse(ack, out var code, out var controlId);

        Assert.Multiple(() =>
        {
            Assert.That(ok, Is.True);
            Assert.That(code, Is.EqualTo(expected));
            Assert.That(controlId, Is.EqualTo("CTRL-7"));
        });
    }

    [Test]
    public void TryParse_MsaAfterErr_StillFound()
    {
        var ack = $"MSH|{Enc}|R|F|S|F|2026||ACK|X9|P|2.5\rERR|||207^x\rMSA|AE|C1\r";

        Assert.That(AckParser.TryParse(ack, out var code, out _), Is.True);
        Assert.That(code, Is.EqualTo(AckCode.AE));
    }

    [Test]
    public void TryParse_LineFeedSegments_Parsed()
    {
        var ack = $"MSH|{Enc}|R|F|S|F|2026||ACK|X9|P|2.5\nMSA|AA|C1\n";

        Assert.That(AckParser.TryParse(ack, out _, out var id), Is.True);
        Assert.That(id, Is.EqualTo("C1"));
    }

    [TestCase("")]
    [TestCase("garbage")]
    [TestCase("PID|1\r")]
    public void TryParse_NotAnAck_ReturnsFalse(string text)
    {
        Assert.That(AckParser.TryParse(text, out _, out _), Is.False);
    }

    [Test]
    public void TryParse_MsaWithUnknownCode_ReturnsFalse()
    {
        var ack = $"MSH|{Enc}|R|F|S|F|2026||ACK|X9|P|2.5\rMSA|ZZ|C1\r";

        Assert.That(AckParser.TryParse(ack, out _, out _), Is.False);
    }

    [Test]
    public void TryParse_MshWithoutMsa_ReturnsFalse()
    {
        Assert.That(AckParser.TryParse($"MSH|{Enc}|R|F|S|F|2026||ACK|X9|P|2.5\r", out _, out _), Is.False);
    }
}
