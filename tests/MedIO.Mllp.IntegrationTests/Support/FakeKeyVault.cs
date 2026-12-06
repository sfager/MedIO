using System.Collections.Concurrent;
using System.Security.Cryptography.X509Certificates;
using MedIO.Mllp.KeyVault;

namespace MedIO.Mllp.IntegrationTests.Support;

/// <summary>An in-memory stand-in for Key Vault. Each download returns a fresh copy, as the real client would.</summary>
internal sealed class FakeKeyVault : IKeyVaultCertificateSource
{
    private readonly ConcurrentDictionary<string, X509Certificate2> _certificates = new();
    private int _downloads;

    /// <summary>When set, every download throws this, like an unreachable vault.</summary>
    public Exception? Failure { get; set; }

    public int Downloads => Volatile.Read(ref _downloads);

    public ConcurrentQueue<string> Requested { get; } = new();

    /// <summary>Publishes a new version of a certificate.</summary>
    public void Set(string name, X509Certificate2 certificate) => _certificates[name] = certificate;

    public ValueTask<X509Certificate2> DownloadAsync(string name, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _downloads);
        Requested.Enqueue(name);
        if (Failure is { } failure)
        {
            throw failure;
        }

        if (!_certificates.TryGetValue(name, out var certificate))
        {
            throw new KeyNotFoundException($"No certificate '{name}' in the fake vault.");
        }

        // Public-only certificates (a vault key that is not exportable) come back without a key.
        var copy = certificate.HasPrivateKey
            ? X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx, "t"), "t", X509KeyStorageFlags.Exportable)
            : X509CertificateLoader.LoadCertificate(certificate.RawData);
        return ValueTask.FromResult(copy);
    }
}
