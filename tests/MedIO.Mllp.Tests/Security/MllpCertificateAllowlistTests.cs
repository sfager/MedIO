using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MedIO.Mllp.Configuration;
using MedIO.Mllp.Security;

namespace MedIO.Mllp.Tests.Security;

[TestFixture]
public class MllpCertificateAllowlistTests
{
    private static X509Certificate2 Issue(string subject, string issuerSubject, out X509Certificate2 issuer)
    {
        using var caKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var caRequest = new CertificateRequest(issuerSubject, caKey, HashAlgorithmName.SHA256);
        caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        issuer = caRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
        return request.Create(issuer, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2), RandomNumberGenerator.GetBytes(8));
    }

    private static MllpCertificateRule Rule(string subject, string issuer) => new() { Subject = subject, Issuer = issuer };

    [Test]
    public void Matches_SubjectAndIssuerBothEqual_ReturnsTrue()
    {
        using var cert = Issue("CN=lab.example.org, O=Example Lab", "CN=Example CA", out var ca);
        using var _ = ca;

        Assert.That(MllpCertificateAllowlist.Matches(cert, [Rule("CN=lab.example.org, O=Example Lab", "CN=Example CA")]), Is.True);
    }

    [Test]
    public void Matches_DifferentSpacingAndCase_StillMatches()
    {
        using var cert = Issue("CN=lab.example.org, O=Example Lab", "CN=Example CA", out var ca);
        using var _ = ca;

        Assert.That(MllpCertificateAllowlist.Matches(cert, [Rule("cn=LAB.example.org,o=example lab", "CN=EXAMPLE CA")]), Is.True);
    }

    [Test]
    public void Matches_SameSubjectFromAnotherIssuer_ReturnsFalse()
    {
        using var cert = Issue("CN=lab.example.org", "CN=Rogue CA", out var ca);
        using var _ = ca;

        Assert.That(MllpCertificateAllowlist.Matches(cert, [Rule("CN=lab.example.org", "CN=Example CA")]), Is.False);
    }

    [Test]
    public void Matches_SameIssuerWithAnotherSubject_ReturnsFalse()
    {
        using var cert = Issue("CN=other.example.org", "CN=Example CA", out var ca);
        using var _ = ca;

        Assert.That(MllpCertificateAllowlist.Matches(cert, [Rule("CN=lab.example.org", "CN=Example CA")]), Is.False);
    }

    [Test]
    public void Matches_RenewedCertificateWithAnotherThumbprint_StillMatches()
    {
        using var first = Issue("CN=lab.example.org", "CN=Example CA", out var ca1);
        using var second = Issue("CN=lab.example.org", "CN=Example CA", out var ca2);
        using var _1 = ca1;
        using var _2 = ca2;
        var rules = new[] { Rule("CN=lab.example.org", "CN=Example CA") };

        Assert.Multiple(() =>
        {
            Assert.That(first.Thumbprint, Is.Not.EqualTo(second.Thumbprint));
            Assert.That(MllpCertificateAllowlist.Matches(first, rules), Is.True);
            Assert.That(MllpCertificateAllowlist.Matches(second, rules), Is.True);
        });
    }

    [Test]
    public void Matches_SecondRuleMatches_ReturnsTrue()
    {
        using var cert = Issue("CN=b", "CN=CA", out var ca);
        using var _ = ca;

        Assert.That(MllpCertificateAllowlist.Matches(cert, [Rule("CN=a", "CN=CA"), Rule("CN=b", "CN=CA")]), Is.True);
    }

    [Test]
    public void Matches_NoRules_ReturnsFalse()
    {
        using var cert = Issue("CN=a", "CN=CA", out var ca);
        using var _ = ca;

        Assert.That(MllpCertificateAllowlist.Matches(cert, []), Is.False);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    [TestCase("not a distinguished name")]
    public void TryNormalize_InvalidName_ReturnsFalse(string? name)
    {
        Assert.That(MllpCertificateAllowlist.TryNormalize(name, out _), Is.False);
    }
}
