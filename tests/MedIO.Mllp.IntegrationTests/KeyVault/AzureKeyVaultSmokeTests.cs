using Azure.Identity;
using Azure.Security.KeyVault.Certificates;
using MedIO.Mllp.KeyVault;

namespace MedIO.Mllp.IntegrationTests.KeyVault;

/// <summary>
/// Opt-in check against a real Azure Key Vault. Skipped unless both environment variables are set:
/// <c>MEDIO_TEST_KEYVAULT_URI</c> (for example https://my-vault.vault.azure.net/) and <c>MEDIO_TEST_KEYVAULT_CERT</c>
/// (the name of a certificate with an exportable key). Authenticates with <c>DefaultAzureCredential</c>, so a developer's
/// own sign-in works. Nothing here is a secret; no vault is needed for the rest of the suite.
/// </summary>
[TestFixture]
public class AzureKeyVaultSmokeTests
{
    [Test]
    public async Task DownloadAsync_RealVault_ReturnsACertificateWithAUsablePrivateKey()
    {
        var uri = Environment.GetEnvironmentVariable("MEDIO_TEST_KEYVAULT_URI");
        var name = Environment.GetEnvironmentVariable("MEDIO_TEST_KEYVAULT_CERT");
        if (string.IsNullOrWhiteSpace(uri) || string.IsNullOrWhiteSpace(name))
        {
            Assert.Ignore("Set MEDIO_TEST_KEYVAULT_URI and MEDIO_TEST_KEYVAULT_CERT to run against a real Key Vault.");
        }

        var source = new AzureKeyVaultCertificateSource(new CertificateClient(new Uri(uri!), new DefaultAzureCredential()));

        using var certificate = await source.DownloadAsync(name!, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(certificate.HasPrivateKey, Is.True, "the Key Vault key must be exportable");
            Assert.That(certificate.NotAfter, Is.GreaterThan(DateTime.Now));
        });
    }
}
