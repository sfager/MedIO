using System.Security.Cryptography.X509Certificates;
using MedIO.Mllp.Acks;
using MedIO.Mllp.Client;
using MedIO.Mllp.Configuration;
using MedIO.Mllp.IntegrationTests.Support;
using MedIO.Mllp.Security;
using MedIO.Mllp.Server;

namespace MedIO.Mllp.IntegrationTests.Client;

[TestFixture]
public class MllpClientTlsTests
{
    private TestPki _pki = null!;
    private X509Certificate2 _serverCert = null!;
    private X509Certificate2 _clientCert = null!;

    [OneTimeSetUp]
    public void CreateCertificates()
    {
        _pki = new TestPki();
        _serverCert = _pki.IssueServer();
        _clientCert = _pki.IssueClient();
    }

    [OneTimeTearDown]
    public void DisposeCertificates()
    {
        _clientCert.Dispose();
        _serverCert.Dispose();
        _pki.Dispose();
    }

    private Task<ServerHarness> StartServer(MllpTransport transport, IMllpCertificateValidator? validator = null)
    {
        void Configure(MllpOptions o) => o.Partners["P"] = new MllpPartnerOptions
        {
            Listen = "127.0.0.1:0",
            Transport = transport,
            CertificateRef = "server",
            Feeds = { ["Results"] = new MllpFeedOptions { Preset = "Results" } },
        };

        var certs = new StaticCertificateProvider(new Dictionary<string, X509Certificate2> { ["server"] = _serverCert });
        return ServerHarness.StartAsync(Configure, certificates: certs, validator: validator ?? _pki.Validator());
    }

    private ClientHarness ClientTo(int port, MllpTransport transport, IMllpCertificateValidator? validator = null, X509Certificate2? clientCert = null)
    {
        void Configure(MllpOptions o) => o.Partners["P"] = new MllpPartnerOptions
        {
            Endpoint = $"127.0.0.1:{port}",
            Transport = transport,
            CertificateRef = transport == MllpTransport.MutualTls ? "client" : null,
            Feeds = { ["Results"] = new MllpFeedOptions { Preset = "Results", MaxRetries = 3 } },
        };

        var certs = new StaticCertificateProvider(new Dictionary<string, X509Certificate2> { ["client"] = clientCert ?? _clientCert });
        return ClientHarness.Create(o =>
        {
            Configure(o);
            o.RetryBaseDelay = TimeSpan.FromMilliseconds(10);
            o.RetryMaxDelay = TimeSpan.FromMilliseconds(20);
        }, certs, validator ?? _pki.Validator());
    }

    [Test]
    public async Task SendAsync_Tls_DeliversOverAnEncryptedLink()
    {
        await using var server = await StartServer(MllpTransport.Tls);
        await using var clients = ClientTo(server.PortOf(), MllpTransport.Tls);

        var result = await clients.Client().SendAsync(Hl7Samples.Message(controlId: "T-1"), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Code, Is.EqualTo(AckCode.AA));
            Assert.That(server.Handler.Received.Single().Header.ControlId, Is.EqualTo("T-1"));
        });
    }

    [Test]
    public async Task SendAsync_MutualTls_PresentsTheClientCertificate()
    {
        await using var server = await StartServer(MllpTransport.MutualTls);
        await using var clients = ClientTo(server.PortOf(), MllpTransport.MutualTls);

        var result = await clients.Client().SendAsync(Hl7Samples.Message(controlId: "M-1"), CancellationToken.None);

        Assert.That(result.Code, Is.EqualTo(AckCode.AA));
    }

    [Test]
    public async Task SendAsync_ServerCertificateNotTrusted_FailsWithoutRetrying()
    {
        await using var server = await StartServer(MllpTransport.Tls);
        await using var clients = ClientTo(server.PortOf(), MllpTransport.Tls, validator: new DefaultMllpCertificateValidator());

        var ex = Assert.ThrowsAsync<MllpSendException>(async () => await clients.Client().SendAsync(Hl7Samples.Message(), CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(ex!.Attempts, Is.EqualTo(1), "a TLS failure is not retried");
            Assert.That(server.Handler.Received, Is.Empty);
        });
    }

    [Test]
    public async Task SendAsync_MutualTlsWithAnUntrustedClientCertificate_IsRefusedByTheServer()
    {
        await using var server = await StartServer(MllpTransport.MutualTls);
        using var stranger = TestPki.SelfSignedClient();
        await using var clients = ClientTo(server.PortOf(), MllpTransport.MutualTls, clientCert: stranger);

        Assert.CatchAsync<MllpSendException>(async () => await clients.Client().SendAsync(Hl7Samples.Message(), CancellationToken.None));

        Assert.That(server.Handler.Received, Is.Empty);
    }

    [Test]
    public async Task Get_MutualTlsWithoutCertificateProvider_Throws()
    {
        await using var clients = ClientHarness.Create(o => o.Partners["P"] = new MllpPartnerOptions
        {
            Endpoint = "127.0.0.1:2575",
            Transport = MllpTransport.MutualTls,
            CertificateRef = "client",
            Feeds = { ["Results"] = new MllpFeedOptions { Preset = "Results" } },
        });

        Assert.Throws<InvalidOperationException>(() => clients.Factory.Get("P", "Results"));
    }
}
