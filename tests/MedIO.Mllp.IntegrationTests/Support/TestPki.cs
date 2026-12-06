using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MedIO.Mllp.Security;

namespace MedIO.Mllp.IntegrationTests.Support;

/// <summary>A throwaway CA that issues server and client certificates, generated at test time. Nothing here is a real secret.</summary>
internal sealed class TestPki : IDisposable
{
    private readonly ECDsa _caKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly List<X509Certificate2> _issued = [];

    public TestPki()
    {
        var request = new CertificateRequest("CN=MedIO Test CA", _caKey, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        Ca = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
    }

    public X509Certificate2 Ca { get; }

    /// <summary>A server certificate for localhost and 127.0.0.1.</summary>
    public X509Certificate2 IssueServer() => Issue("CN=localhost", "1.3.6.1.5.5.7.3.1", withSan: true);

    /// <summary>A client certificate with the given subject.</summary>
    public X509Certificate2 IssueClient(string subject = "CN=test-client") => Issue(subject, "1.3.6.1.5.5.7.3.2", withSan: false);

    /// <summary>A client certificate signed by nobody the server trusts.</summary>
    public static X509Certificate2 SelfSignedClient()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=untrusted-client", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.2")], false));
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return Reload(cert);
    }

    /// <summary>Trusts certificates chained to this CA and rejects name mismatches and missing certificates.</summary>
    public IMllpCertificateValidator Validator() => new CaValidator(Ca);

    public void Dispose()
    {
        foreach (var cert in _issued)
        {
            cert.Dispose();
        }

        Ca.Dispose();
        _caKey.Dispose();
    }

    private X509Certificate2 Issue(string subject, string ekuOid, bool withSan)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(ekuOid)], false));
        if (withSan)
        {
            var san = new SubjectAlternativeNameBuilder();
            san.AddDnsName("localhost");
            san.AddIpAddress(IPAddress.Loopback);
            request.CertificateExtensions.Add(san.Build());
        }

        var serial = RandomNumberGenerator.GetBytes(8);
        using var signed = request.Create(Ca, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2), serial);
        using var withKey = signed.CopyWithPrivateKey(key);
        var cert = Reload(withKey);
        _issued.Add(cert);
        return cert;
    }

    /// <summary>Round-trips through PKCS#12 so the key is usable by Windows' TLS stack.</summary>
    private static X509Certificate2 Reload(X509Certificate2 cert) =>
        X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx, "test"), "test", X509KeyStorageFlags.Exportable);

    private sealed class CaValidator(X509Certificate2 ca) : IMllpCertificateValidator
    {
        public bool Validate(X509Certificate2? certificate, X509Chain? chain, SslPolicyErrors errors, MllpTlsRole role)
        {
            if (certificate is null || (errors & (SslPolicyErrors.RemoteCertificateNotAvailable | SslPolicyErrors.RemoteCertificateNameMismatch)) != 0)
            {
                return false;
            }

            using var custom = new X509Chain();
            custom.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            custom.ChainPolicy.CustomTrustStore.Add(ca);
            custom.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            return custom.Build(certificate);
        }
    }
}

/// <summary>Serves certificates from memory by <c>CertificateRef</c>.</summary>
internal sealed class StaticCertificateProvider(IReadOnlyDictionary<string, X509Certificate2> certificates) : IMllpCertificateProvider
{
    public ValueTask<X509Certificate2> GetCertificateAsync(string certificateRef, CancellationToken cancellationToken) =>
        certificates.TryGetValue(certificateRef, out var cert)
            ? new ValueTask<X509Certificate2>(cert)
            : throw new KeyNotFoundException($"No test certificate named '{certificateRef}'.");
}
