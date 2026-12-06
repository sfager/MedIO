using System.Security.Cryptography.X509Certificates;
using Azure.Security.KeyVault.Certificates;

namespace MedIO.Mllp.KeyVault;

/// <summary>Downloads certificates from Azure Key Vault.</summary>
internal sealed class AzureKeyVaultCertificateSource : IKeyVaultCertificateSource
{
    private readonly CertificateClient _client;

    public AzureKeyVaultCertificateSource(CertificateClient client) => _client = client;

    public async ValueTask<X509Certificate2> DownloadAsync(string name, CancellationToken cancellationToken)
    {
        // Returns the newest enabled version with its private key (the key must be exportable in the certificate's policy).
        var options = new DownloadCertificateOptions(name) { KeyStorageFlags = X509KeyStorageFlags.Exportable };
        var response = await _client.DownloadCertificateAsync(options, cancellationToken).ConfigureAwait(false);
        using var downloaded = response.Value;

        // Windows' TLS stack (SChannel) cannot use a key that only lives in memory behind this object; round-tripping
        // through PKCS#12 gives it one it can. The same works on Linux and macOS.
        var pfx = downloaded.Export(X509ContentType.Pfx, string.Empty);
        return X509CertificateLoader.LoadPkcs12(pfx, string.Empty, X509KeyStorageFlags.Exportable);
    }
}
