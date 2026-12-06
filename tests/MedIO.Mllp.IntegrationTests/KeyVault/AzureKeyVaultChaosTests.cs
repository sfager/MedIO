using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Identity;
using Azure.Security.KeyVault.Certificates;
using MedIO.Mllp.Acks;
using MedIO.Mllp.Configuration;
using MedIO.Mllp.IntegrationTests.Support;
using MedIO.Mllp.KeyVault;

namespace MedIO.Mllp.IntegrationTests.KeyVault;

/// <summary>
/// Phase 7 chaos checks against a real Azure Key Vault: rotate a certificate, then cut the vault connection. Skipped unless
/// <c>MEDIO_TEST_KEYVAULT_URI</c> is set. The test creates its own throwaway certificate (<c>medio-chaos-*</c>), so it needs
/// the Certificates Officer role on the vault, and it deletes and purges that certificate afterwards. Existing certificates are
/// not touched. The vault connection is cut by a pipeline policy that fails the SDK's HTTP calls on demand.
/// </summary>
[TestFixture]
public class AzureKeyVaultChaosTests
{
    private sealed class OutagePolicy : HttpPipelinePolicy
    {
        public volatile bool Down;

        public override void Process(HttpMessage message, ReadOnlyMemory<HttpPipelinePolicy> pipeline)
        {
            if (Down)
            {
                throw new HttpRequestException("simulated Key Vault outage");
            }

            ProcessNext(message, pipeline);
        }

        public override async ValueTask ProcessAsync(HttpMessage message, ReadOnlyMemory<HttpPipelinePolicy> pipeline)
        {
            if (Down)
            {
                throw new HttpRequestException("simulated Key Vault outage");
            }

            await ProcessNextAsync(message, pipeline);
        }
    }

    private static byte[] NewPfx()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=medio-chaos", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(2));
        return cert.Export(X509ContentType.Pfx, string.Empty);
    }

    private static async Task<string> ImportAsync(CertificateClient client, string name)
    {
        var pfx = NewPfx();
        var imported = await client.ImportCertificateAsync(new ImportCertificateOptions(name, pfx));
        return imported.Value.Properties.Version!;
    }

    private static SslClientAuthenticationOptions ClientTls(Action<string> served) => new()
    {
        TargetHost = "127.0.0.1",
        EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
        CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
        RemoteCertificateValidationCallback = (_, cert, _, _) =>
        {
            using var presented = new X509Certificate2(cert!);
            served(presented.Thumbprint);
            return presented.Subject == "CN=medio-chaos"; // self-signed test certificates: accept only those, the test is about which one is served
        },
    };

    private static async Task<string> ServedThumbprintAsync(int port, string controlId)
    {
        string? served = null;
        await using var client = await RawMllpClient.ConnectAsync(port, ClientTls(t => served = t));
        await client.SendAsync(Hl7Samples.Message(controlId: controlId));
        var ack = await client.ReadAckAsync(TimeSpan.FromSeconds(10));
        Assert.That(ack?.Code, Is.EqualTo(AckCode.AA), "the server must keep acknowledging");
        return served!;
    }

    private static async Task<string> WaitForThumbprintAsync(int port, string wanted, TimeSpan within)
    {
        var deadline = DateTime.UtcNow + within;
        string last = string.Empty;
        while (DateTime.UtcNow < deadline)
        {
            last = await ServedThumbprintAsync(port, "CHAOS-WAIT");
            if (last == wanted)
            {
                break;
            }

            await Task.Delay(250);
        }

        return last;
    }

    [Test]
    public async Task RealVault_RotateCertificateThenDropConnection_RotationReachesNewConnectionsAndOutageKeepsServing()
    {
        var uri = Environment.GetEnvironmentVariable("MEDIO_TEST_KEYVAULT_URI");
        if (string.IsNullOrWhiteSpace(uri))
        {
            Assert.Ignore("Set MEDIO_TEST_KEYVAULT_URI to run the chaos checks against a real Key Vault.");
        }

        var outage = new OutagePolicy();
        var options = new CertificateClientOptions { Retry = { MaxRetries = 0 } };
        options.AddPolicy(outage, HttpPipelinePosition.PerRetry);
        var credential = new DefaultAzureCredential();
        var providerClient = new CertificateClient(new Uri(uri!), credential, options);
        var adminClient = new CertificateClient(new Uri(uri!), credential);
        var name = "medio-chaos-" + Guid.NewGuid().ToString("N")[..8];

        try
        {
            var interval = TimeSpan.FromSeconds(3);
            var v1 = await adminClient.ImportCertificateAsync(new ImportCertificateOptions(name, NewPfx()));
            var thumb1 = Convert.ToHexString(v1.Value.Properties.X509Thumbprint);

            void Configure(MllpOptions o)
            {
                o.Partners["P"] = new MllpPartnerOptions
                {
                    Listen = "127.0.0.1:0",
                    Transport = MllpTransport.Tls,
                    CertificateRef = name,
                    Feeds = { ["Results"] = new MllpFeedOptions { Preset = "Results" } },
                };
                o.CertificateRefreshInterval = interval;
            }

            var forCatalog = new MllpOptions();
            Configure(forCatalog);
            var logs = new LogSink();
            var wrapped = Microsoft.Extensions.Options.Options.Create(forCatalog);
            using var provider = new KeyVaultCertificateProvider(
                new AzureKeyVaultCertificateSource(providerClient),
                new MllpFeedCatalog(wrapped),
                wrapped,
                new SinkLogger<KeyVaultCertificateProvider>(logs));
            await provider.StartAsync(CancellationToken.None);
            await using var server = await ServerHarness.StartAsync(Configure, certificates: provider);
            var port = server.PortOf();

            var before = await ServedThumbprintAsync(port, "CHAOS-BEFORE");

            // 1. Rotate: a new version in the real vault reaches new connections within one interval.
            var rotateStarted = DateTime.UtcNow;
            var v2 = await adminClient.ImportCertificateAsync(new ImportCertificateOptions(name, NewPfx()));
            var thumb2 = Convert.ToHexString(v2.Value.Properties.X509Thumbprint);
            var afterRotate = await WaitForThumbprintAsync(port, thumb2, interval + TimeSpan.FromSeconds(10));
            var rotateTook = DateTime.UtcNow - rotateStarted;

            // 2. Drop the vault connection, publish a third version meanwhile, and keep serving on the last good certificate.
            outage.Down = true;
            var v3 = await adminClient.ImportCertificateAsync(new ImportCertificateOptions(name, NewPfx()));
            var thumb3 = Convert.ToHexString(v3.Value.Properties.X509Thumbprint);
            await Task.Delay(interval * 2 + TimeSpan.FromSeconds(1));
            var during = await ServedThumbprintAsync(port, "CHAOS-DOWN");

            // 3. Restore the connection: the provider catches up to the newest version.
            outage.Down = false;
            var afterRestore = await WaitForThumbprintAsync(port, thumb3, interval + TimeSpan.FromSeconds(10));

            TestContext.Out.WriteLine($"v1 {thumb1[..8]} v2 {thumb2[..8]} v3 {thumb3[..8]}; rotation reached new connections in {rotateTook.TotalSeconds:F1}s (interval {interval.TotalSeconds:F0}s)");

            Assert.Multiple(() =>
            {
                Assert.That(before, Is.EqualTo(thumb1), "before rotation, the first version is served");
                Assert.That(afterRotate, Is.EqualTo(thumb2), "after rotation, new connections get the new version");
                Assert.That(rotateTook, Is.LessThan(interval + TimeSpan.FromSeconds(10)), "within one refresh interval plus the download time");
                Assert.That(during, Is.EqualTo(thumb2), "with the vault unreachable, the last good certificate is still served");
                Assert.That(logs.Lines, Has.Some.Contains("still using the last good certificate"), "the outage is logged");
                Assert.That(afterRestore, Is.EqualTo(thumb3), "once the vault is back, the newest version is picked up");
            });
        }
        finally
        {
            outage.Down = false;
            try
            {
                await (await adminClient.StartDeleteCertificateAsync(name)).WaitForCompletionAsync();
                await adminClient.PurgeDeletedCertificateAsync(name);
            }
            catch (Exception ex)
            {
                TestContext.Out.WriteLine($"cleanup of {name} failed: {ex.Message}");
            }
        }
    }
}
