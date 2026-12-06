using MedIO.Mllp.Configuration;

namespace MedIO.Mllp.Tests.Configuration;

[TestFixture]
public class MllpEndpointTests
{
    [TestCase("mllp.example:2575", "mllp.example", 2575)]
    [TestCase("mllp.example:9000", "mllp.example", 9000)]
    [TestCase("mllp.example", "mllp.example", 2575)]
    [TestCase("10.0.0.5:2600", "10.0.0.5", 2600)]
    [TestCase("[::1]:2600", "::1", 2600)]
    [TestCase("[::1]", "::1", 2575)]
    public void TryParse_ValidEndpoint_ReturnsHostAndPort(string text, string host, int port)
    {
        var ok = MllpEndpoint.TryParse(text, out var endpoint);

        Assert.Multiple(() =>
        {
            Assert.That(ok, Is.True);
            Assert.That(endpoint, Is.EqualTo(new MllpEndpoint(host, port)));
        });
    }

    [TestCase("")]
    [TestCase("  ")]
    [TestCase(":2575")]
    [TestCase("host:")]
    [TestCase("host:abc")]
    [TestCase("host:0")]
    [TestCase("host:65536")]
    [TestCase("host:-1")]
    [TestCase("a:b:c")]
    [TestCase("[::1")]
    public void TryParse_InvalidEndpoint_ReturnsFalse(string text)
    {
        var ok = MllpEndpoint.TryParse(text, out _);

        Assert.That(ok, Is.False);
    }

    [Test]
    public void ToString_Endpoint_RoundTripsHostColonPort()
    {
        Assert.Multiple(() =>
        {
            Assert.That(new MllpEndpoint("mllp.example", 2575).ToString(), Is.EqualTo("mllp.example:2575"));
            Assert.That(new MllpEndpoint("::1", 2575).ToString(), Is.EqualTo("[::1]:2575"));
        });
    }
}
