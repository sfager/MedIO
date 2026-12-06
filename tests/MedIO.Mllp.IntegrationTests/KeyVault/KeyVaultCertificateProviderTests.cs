using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MedIO.Mllp.Configuration;
using MedIO.Mllp.IntegrationTests.Support;
using MedIO.Mllp.KeyVault;
using MedIO.Mllp.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MedIO.Mllp.IntegrationTests.KeyVault;

[TestFixture]
public class KeyVaultCertificateProviderTests
{
    private TestPki _pki = null!;

    [OneTimeSetUp]
    public void CreatePki() => _pki = new TestPki();

    [OneTimeTearDown]
    public void DisposePki() => _pki.Dispose();

    internal static MllpOptions Options(TimeSpan? interval = null)
    {
        var options = new MllpOptions { CertificateRefreshInterval = interval ?? TimeSpan.FromHours(1) };
        options.Partners["P"] = new MllpPartnerOptions
        {
            Listen = "127.0.0.1:2575",
            Transport = MllpTransport.Tls,
            CertificateRef = "server",
            Feeds = { ["Results"] = new MllpFeedOptions { Preset = "Results" } },
        };
        options.Partners["Q"] = new MllpPartnerOptions
        {
            Endpoint = "127.0.0.1:2576",
            Transport = MllpTransport.MutualTls,
            CertificateRef = "client",
            Feeds = { ["Orders"] = new MllpFeedOptions { Preset = "Orders" } },
        };
        options.Partners["Plain"] = new MllpPartnerOptions
        {
            Listen = "127.0.0.1:2577",
            Transport = MllpTransport.PlainTcp,
            AllowPlainTcp = true,
            CertificateRef = "never-loaded",
            Feeds = { ["Results"] = new MllpFeedOptions { Preset = "Results" } },
        };
        return options;
    }

    internal static KeyVaultCertificateProvider Create(FakeKeyVault vault, MllpOptions options, LogSink? logs = null)
    {
        logs ??= new LogSink();
        var wrapped = Microsoft.Extensions.Options.Options.Create(options);
        return new KeyVaultCertificateProvider(vault, new MllpFeedCatalog(wrapped), wrapped, new SinkLogger<KeyVaultCertificateProvider>(logs));
    }

    private static X509Certificate2 PublicOnly(X509Certificate2 certificate) => X509CertificateLoader.LoadCertificate(certificate.RawData);

    private static X509Certificate2 ExpiredCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=expired", key, HashAlgorithmName.SHA256);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-10), DateTimeOffset.UtcNow.AddDays(-1));
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx, "t"), "t", X509KeyStorageFlags.Exportable);
    }

    [Test]
    public async Task StartAsync_LoadsEveryTlsCertificateRefAndSkipsPlainFeeds()
    {
        var vault = new FakeKeyVault();
        vault.Set("server", _pki.IssueServer());
        vault.Set("client", _pki.IssueClient());
        using var provider = Create(vault, Options());

        await provider.StartAsync(CancellationToken.None);
        await provider.StopAsync(CancellationToken.None);

        Assert.That(vault.Requested.OrderBy(n => n, StringComparer.Ordinal), Is.EqualTo(new[] { "client", "server" }));
    }

    [Test]
    public async Task GetCertificateAsync_LoadedRef_ReturnsTheCachedCertificateWithoutAnotherDownload()
    {
        var vault = new FakeKeyVault();
        vault.Set("server", _pki.IssueServer());
        vault.Set("client", _pki.IssueClient());
        using var provider = Create(vault, Options());
        await provider.StartAsync(CancellationToken.None);
        var downloads = vault.Downloads;

        var first = await provider.GetCertificateAsync("server", CancellationToken.None);
        var second = await provider.GetCertificateAsync("server", CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(second, Is.SameAs(first));
            Assert.That(vault.Downloads, Is.EqualTo(downloads));
            Assert.That(first.HasPrivateKey, Is.True);
        });
        await provider.StopAsync(CancellationToken.None);
    }

    [Test]
    public async Task GetCertificateAsync_RefNotSeenAtStartup_IsLoadedOnDemand()
    {
        var vault = new FakeKeyVault();
        vault.Set("adhoc", _pki.IssueServer());
        using var provider = Create(vault, Options());

        var certificate = await provider.GetCertificateAsync("adhoc", CancellationToken.None);

        Assert.That(certificate.HasPrivateKey, Is.True);
    }

    [Test]
    public void StartAsync_VaultUnreachable_FailsTheHostStart()
    {
        var vault = new FakeKeyVault { Failure = new HttpRequestException("vault unreachable") };
        using var provider = Create(vault, Options());

        var ex = Assert.ThrowsAsync<HttpRequestException>(async () => await provider.StartAsync(CancellationToken.None));

        Assert.That(ex!.Message, Does.Contain("unreachable"));
    }

    [Test]
    public void StartAsync_CertificateWithoutPrivateKey_FailsAndSaysWhy()
    {
        var vault = new FakeKeyVault();
        using var server = _pki.IssueServer();
        vault.Set("server", PublicOnly(server));
        using var provider = Create(vault, Options());

        var ex = Assert.ThrowsAsync<InvalidOperationException>(async () => await provider.StartAsync(CancellationToken.None));

        Assert.That(ex!.Message, Does.Contain("private key").And.Contain("exportable"));
    }

    [Test]
    public void StartAsync_ExpiredCertificate_Fails()
    {
        var vault = new FakeKeyVault();
        vault.Set("server", ExpiredCertificate());
        using var provider = Create(vault, Options());

        var ex = Assert.ThrowsAsync<InvalidOperationException>(async () => await provider.StartAsync(CancellationToken.None));

        Assert.That(ex!.Message, Does.Contain("expired"));
    }

    [Test]
    public async Task RefreshAllAsync_NewVersionInTheVault_IsServedFromThenOn()
    {
        var vault = new FakeKeyVault();
        using var v1 = _pki.IssueServer();
        using var v2 = _pki.IssueServer();
        vault.Set("server", v1);
        vault.Set("client", _pki.IssueClient());
        var logs = new LogSink();
        using var provider = Create(vault, Options(), logs);
        await provider.StartAsync(CancellationToken.None);
        var before = await provider.GetCertificateAsync("server", CancellationToken.None);

        vault.Set("server", v2);
        await provider.RefreshAllAsync(CancellationToken.None);
        var after = await provider.GetCertificateAsync("server", CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(before.Thumbprint, Is.EqualTo(v1.Thumbprint));
            Assert.That(after.Thumbprint, Is.EqualTo(v2.Thumbprint));
            Assert.That(logs.Lines, Has.Some.Contains("rotated"));
        });
        await provider.StopAsync(CancellationToken.None);
    }

    [Test]
    public async Task RefreshAllAsync_SameCertificate_KeepsTheCurrentInstance()
    {
        var vault = new FakeKeyVault();
        vault.Set("server", _pki.IssueServer());
        vault.Set("client", _pki.IssueClient());
        using var provider = Create(vault, Options());
        await provider.StartAsync(CancellationToken.None);
        var before = await provider.GetCertificateAsync("server", CancellationToken.None);

        await provider.RefreshAllAsync(CancellationToken.None);

        Assert.That(await provider.GetCertificateAsync("server", CancellationToken.None), Is.SameAs(before));
        await provider.StopAsync(CancellationToken.None);
    }

    [Test]
    public async Task RefreshAllAsync_VaultUnreachable_KeepsTheLastGoodCertificateLogsAndCountsTheFailure()
    {
        var vault = new FakeKeyVault();
        using var v1 = _pki.IssueServer();
        using var v2 = _pki.IssueServer();
        vault.Set("server", v1);
        vault.Set("client", _pki.IssueClient());
        var logs = new LogSink();
        using var metrics = new MetricsCollector();
        using var provider = Create(vault, Options(), logs);
        await provider.StartAsync(CancellationToken.None);

        vault.Failure = new HttpRequestException("503 from vault");
        await provider.RefreshAllAsync(CancellationToken.None);
        var during = await provider.GetCertificateAsync("server", CancellationToken.None);

        vault.Failure = null;
        vault.Set("server", v2);
        await provider.RefreshAllAsync(CancellationToken.None);
        var recovered = await provider.GetCertificateAsync("server", CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(during.Thumbprint, Is.EqualTo(v1.Thumbprint), "last good certificate stays in use");
            Assert.That(recovered.Thumbprint, Is.EqualTo(v2.Thumbprint), "and refresh recovers on its own");
            Assert.That(logs.Entries, Has.Some.Matches<(LogLevel Level, string Text)>(e => e.Level == LogLevel.Error && e.Text.Contains("still using the last good certificate", StringComparison.Ordinal)));
            Assert.That(metrics.Get("mllp.certificates.refreshes", "mllp.certificate=server", "mllp.result=failure"), Is.EqualTo(1));
            Assert.That(metrics.Get("mllp.certificates.refreshes", "mllp.certificate=server", "mllp.result=success"), Is.GreaterThanOrEqualTo(1));
        });
        await provider.StopAsync(CancellationToken.None);
    }

    [Test]
    public async Task RefreshAllAsync_ReplacementIsExpired_IsRejectedAndTheCurrentOneStays()
    {
        var vault = new FakeKeyVault();
        using var v1 = _pki.IssueServer();
        vault.Set("server", v1);
        vault.Set("client", _pki.IssueClient());
        using var provider = Create(vault, Options());
        await provider.StartAsync(CancellationToken.None);

        vault.Set("server", ExpiredCertificate());
        await provider.RefreshAllAsync(CancellationToken.None);

        Assert.That((await provider.GetCertificateAsync("server", CancellationToken.None)).Thumbprint, Is.EqualTo(v1.Thumbprint));
        await provider.StopAsync(CancellationToken.None);
    }

    [Test]
    public async Task RefreshAllAsync_ReplacementHasNoPrivateKey_IsRejectedAndTheCurrentOneStays()
    {
        var vault = new FakeKeyVault();
        using var v1 = _pki.IssueServer();
        using var v2 = _pki.IssueServer();
        vault.Set("server", v1);
        vault.Set("client", _pki.IssueClient());
        using var provider = Create(vault, Options());
        await provider.StartAsync(CancellationToken.None);

        vault.Set("server", PublicOnly(v2));
        await provider.RefreshAllAsync(CancellationToken.None);

        Assert.That((await provider.GetCertificateAsync("server", CancellationToken.None)).Thumbprint, Is.EqualTo(v1.Thumbprint));
        await provider.StopAsync(CancellationToken.None);
    }

    [Test]
    public async Task RefreshAllAsync_OneCertificateFails_StillRefreshesTheOthers()
    {
        var vault = new FakeKeyVault();
        using var s1 = _pki.IssueServer();
        using var s2 = _pki.IssueServer();
        using var c2 = _pki.IssueClient();
        vault.Set("server", s1);
        vault.Set("client", _pki.IssueClient());
        using var provider = Create(vault, Options());
        await provider.StartAsync(CancellationToken.None);

        vault.Set("server", s2);
        vault.Set("client", PublicOnly(c2));
        await provider.RefreshAllAsync(CancellationToken.None);

        Assert.That((await provider.GetCertificateAsync("server", CancellationToken.None)).Thumbprint, Is.EqualTo(s2.Thumbprint));
        await provider.StopAsync(CancellationToken.None);
    }

    [Test]
    public async Task Provider_RunningInTheBackground_PicksUpANewVersionWithinTheRefreshInterval()
    {
        var vault = new FakeKeyVault();
        using var v1 = _pki.IssueServer();
        using var v2 = _pki.IssueServer();
        vault.Set("server", v1);
        vault.Set("client", _pki.IssueClient());
        using var provider = Create(vault, Options(TimeSpan.FromMilliseconds(100)));
        await provider.StartAsync(CancellationToken.None);

        vault.Set("server", v2);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while ((await provider.GetCertificateAsync("server", CancellationToken.None)).Thumbprint != v2.Thumbprint && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        Assert.That((await provider.GetCertificateAsync("server", CancellationToken.None)).Thumbprint, Is.EqualTo(v2.Thumbprint));
        await provider.StopAsync(CancellationToken.None);
    }

    [Test]
    public async Task AddMllpKeyVaultCertificates_ReplacesTheProviderAndRunsItAsAHostedService()
    {
        var vault = new FakeKeyVault();
        var services = new ServiceCollection();
        services.AddSingleton(typeof(ILogger<>), typeof(SinkLogger<>));
        services.AddSingleton(new LogSink());
        services.AddSingleton<IMllpCertificateProvider>(new StaticCertificateProvider(new Dictionary<string, X509Certificate2>()));
        services.AddMllp(o => o.Partners["P"] = Options().Partners["P"]).AddMllpKeyVaultCertificates(vault);
        await using var provider = services.BuildServiceProvider();

        var hosted = provider.GetServices<IHostedService>().OfType<KeyVaultCertificateProvider>().ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(provider.GetRequiredService<IMllpCertificateProvider>(), Is.InstanceOf<KeyVaultCertificateProvider>());
            Assert.That(hosted, Has.Length.EqualTo(1));
            Assert.That(provider.GetRequiredService<IMllpCertificateProvider>(), Is.SameAs(hosted[0]));
        });
    }

    [Test]
    public void AddMllpKeyVaultCertificates_WithoutAVaultUri_Throws()
    {
        var builder = new ServiceCollection().AddMllp();

        Assert.Throws<ArgumentException>(() => builder.AddMllpKeyVaultCertificates(o => o.ManagedIdentityClientId = "abc"));
    }
}
