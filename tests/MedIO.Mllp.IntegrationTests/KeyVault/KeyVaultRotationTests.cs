using System.Diagnostics;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using MedIO.Mllp.Acks;
using MedIO.Mllp.Configuration;
using MedIO.Mllp.IntegrationTests.Support;
using MedIO.Mllp.Security;

namespace MedIO.Mllp.IntegrationTests.KeyVault;

/// <summary>Phase 3 exit criterion: a certificate rotated in Key Vault reaches new connections within one refresh interval, with no restart and no dropped messages.</summary>
[TestFixture]
public class KeyVaultRotationTests
{
    private TestPki _pki = null!;

    [OneTimeSetUp]
    public void CreatePki() => _pki = new TestPki();

    [OneTimeTearDown]
    public void DisposePki() => _pki.Dispose();

    private SslClientAuthenticationOptions ClientTls(Action<string> onServerCertificate) => new()
    {
        TargetHost = "127.0.0.1",
        EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
        CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
        RemoteCertificateValidationCallback = (_, cert, _, errors) =>
        {
            using var presented = new X509Certificate2(cert!);
            onServerCertificate(presented.Thumbprint);
            return _pki.Validator().Validate(presented, null, errors, MllpTlsRole.Client);
        },
    };

    [Test]
    public async Task Rotation_NewVersionInKeyVault_ReachesNewConnectionsWithinOneIntervalWithoutDroppingMessages()
    {
        var interval = TimeSpan.FromMilliseconds(200);
        var vault = new FakeKeyVault();
        using var v1 = _pki.IssueServer();
        using var v2 = _pki.IssueServer();
        vault.Set("server", v1);

        void Configure(MllpOptions o)
        {
            o.Partners["P"] = new MllpPartnerOptions
            {
                Listen = "127.0.0.1:0",
                Transport = MllpTransport.Tls,
                CertificateRef = "server",
                Feeds = { ["Results"] = new MllpFeedOptions { Preset = "Results" } },
            };
            o.CertificateRefreshInterval = interval;
        }

        var forCatalog = new MllpOptions();
        Configure(forCatalog);
        using var provider = KeyVaultCertificateProviderTests.Create(vault, forCatalog);
        await provider.StartAsync(CancellationToken.None);
        await using var server = await ServerHarness.StartAsync(Configure, certificates: provider);
        var port = server.PortOf();

        // A long-lived connection with steady traffic across the rotation.
        string? longLivedThumbprint = null;
        await using var longLived = await RawMllpClient.ConnectAsync(port, ClientTls(t => longLivedThumbprint = t));
        using var stop = new CancellationTokenSource();
        var sent = 0;
        var acked = 0;
        var traffic = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                var id = $"ROT-{Interlocked.Increment(ref sent)}";
                await longLived.SendAsync(Hl7Samples.Message(controlId: id));
                var ack = await longLived.ReadAckAsync(TimeSpan.FromSeconds(5));
                if (ack is { Code: AckCode.AA } && ack.ControlId == id)
                {
                    Interlocked.Increment(ref acked);
                }
                else
                {
                    return;
                }

                await Task.Delay(5, CancellationToken.None);
            }
        });
        await Task.Delay(300);

        string? before = null;
        await using (var probe = await RawMllpClient.ConnectAsync(port, ClientTls(t => before = t)))
        {
            await probe.SendAsync(Hl7Samples.Message(controlId: "PROBE-BEFORE"));
            await probe.ReadAckAsync();
        }

        // Rotate in the vault, then open new connections until one is served the new certificate.
        var rotated = Stopwatch.StartNew();
        vault.Set("server", v2);
        string? latest = null;
        while (rotated.Elapsed < TimeSpan.FromSeconds(5))
        {
            await using var probe = await RawMllpClient.ConnectAsync(port, ClientTls(t => latest = t));
            if (latest == v2.Thumbprint)
            {
                break;
            }

            await Task.Delay(20);
        }

        var servedAfter = rotated.Elapsed;
        await Task.Delay(300);
        await stop.CancelAsync();
        await traffic;

        Assert.Multiple(() =>
        {
            Assert.That(before, Is.EqualTo(v1.Thumbprint), "before rotation, connections get the old certificate");
            Assert.That(latest, Is.EqualTo(v2.Thumbprint), "after rotation, new connections get the new certificate");
            Assert.That(servedAfter, Is.LessThan(interval + TimeSpan.FromSeconds(1)), "within one refresh interval (plus a margin for the download)");
            Assert.That(longLivedThumbprint, Is.EqualTo(v1.Thumbprint), "an open connection keeps the certificate it started with");
            Assert.That(sent, Is.GreaterThan(20), "traffic really flowed across the rotation");
            Assert.That(acked, Is.EqualTo(sent), "every message sent was acknowledged: nothing dropped");
            Assert.That(server.Handler.Received.Count(m => m.Header.ControlId.StartsWith("ROT-", StringComparison.Ordinal)), Is.EqualTo(sent), "and every one reached the handler");
        });
    }

    [Test]
    public async Task Rotation_VaultGoesDownThenReturns_ServingContinuesAndPicksUpTheNewCertificateWhenItIsBack()
    {
        var interval = TimeSpan.FromMilliseconds(150);
        var vault = new FakeKeyVault();
        using var v1 = _pki.IssueServer();
        using var v2 = _pki.IssueServer();
        vault.Set("server", v1);

        void Configure(MllpOptions o)
        {
            o.Partners["P"] = new MllpPartnerOptions
            {
                Listen = "127.0.0.1:0",
                Transport = MllpTransport.Tls,
                CertificateRef = "server",
                Feeds = { ["Results"] = new MllpFeedOptions { Preset = "Results" } },
            };
            o.CertificateRefreshInterval = interval;
        }

        var forCatalog = new MllpOptions();
        Configure(forCatalog);
        var logs = new LogSink();
        using var provider = KeyVaultCertificateProviderTests.Create(vault, forCatalog, logs);
        await provider.StartAsync(CancellationToken.None);
        await using var server = await ServerHarness.StartAsync(Configure, certificates: provider);
        var port = server.PortOf();

        vault.Failure = new HttpRequestException("vault down");
        vault.Set("server", v2);
        await Task.Delay(interval * 4);
        string? during = null;
        await using (var c = await RawMllpClient.ConnectAsync(port, ClientTls(t => during = t)))
        {
            await c.SendAsync(Hl7Samples.Message(controlId: "DOWN-1"));
            Assert.That((await c.ReadAckAsync())?.Code, Is.EqualTo(AckCode.AA), "still serving with the last good certificate");
        }

        vault.Failure = null;
        string? after = null;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (after != v2.Thumbprint && DateTime.UtcNow < deadline)
        {
            await using var c = await RawMllpClient.ConnectAsync(port, ClientTls(t => after = t));
            await Task.Delay(20);
        }

        Assert.Multiple(() =>
        {
            Assert.That(during, Is.EqualTo(v1.Thumbprint));
            Assert.That(after, Is.EqualTo(v2.Thumbprint));
            Assert.That(logs.Lines, Has.Some.Contains("still using the last good certificate"));
        });
    }
}
