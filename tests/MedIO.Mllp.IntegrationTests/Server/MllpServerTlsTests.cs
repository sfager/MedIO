using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using MedIO.Mllp.Acks;
using MedIO.Mllp.Configuration;
using MedIO.Mllp.IntegrationTests.Support;
using MedIO.Mllp.Security;
using MedIO.Mllp.Server;
using Microsoft.Extensions.DependencyInjection;

namespace MedIO.Mllp.IntegrationTests.Server;

[TestFixture]
public class MllpServerTlsTests
{
    private TestPki _pki = null!;
    private X509Certificate2 _serverCert = null!;

    [OneTimeSetUp]
    public void CreateCertificates()
    {
        _pki = new TestPki();
        _serverCert = _pki.IssueServer();
    }

    [OneTimeTearDown]
    public void DisposeCertificates()
    {
        _serverCert.Dispose();
        _pki.Dispose();
    }

    private Task<ServerHarness> StartTls(MllpTransport transport)
    {
        void Configure(MllpOptions o) => o.Partners["P"] = new MllpPartnerOptions
        {
            Listen = "127.0.0.1:0",
            Transport = transport,
            CertificateRef = "server",
            Feeds = { ["Results"] = new MllpFeedOptions { Preset = "Results" } },
        };

        var certs = new StaticCertificateProvider(new Dictionary<string, X509Certificate2> { ["server"] = _serverCert });
        return ServerHarness.StartAsync(Configure, certificates: certs, validator: _pki.Validator());
    }

    private SslClientAuthenticationOptions ClientTls(X509Certificate2? clientCertificate = null) => new()
    {
        TargetHost = "127.0.0.1",
        EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
        ClientCertificates = clientCertificate is null ? null : [clientCertificate],
        CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
        RemoteCertificateValidationCallback = (_, cert, _, errors) =>
            _pki.Validator().Validate(cert is null ? null : new X509Certificate2(cert), null, errors, MllpTlsRole.Client),
    };

    /// <summary>Connects, sends one message and returns the ACK, or <see langword="null"/> if TLS or the exchange failed.</summary>
    private static async Task<ReceivedAck?> TryExchange(int port, SslClientAuthenticationOptions tls)
    {
        try
        {
            await using var client = await RawMllpClient.ConnectAsync(port, tls);
            await client.SendAsync(Hl7Samples.Message(controlId: "TLS-1"));
            return await client.ReadAckAsync();
        }
        catch (Exception ex) when (ex is AuthenticationException or System.IO.IOException or System.Net.Sockets.SocketException)
        {
            return null;
        }
    }

    [Test]
    public async Task Server_Tls_ServesAClientThatTrustsItsCertificate()
    {
        await using var server = await StartTls(MllpTransport.Tls);

        var ack = await TryExchange(server.PortOf(), ClientTls());
        Assert.That(ack?.Code, Is.EqualTo(AckCode.AA));
    }

    [Test]
    public async Task Server_Tls_RejectsAClientThatDoesNotTrustItsCertificate()
    {
        await using var server = await StartTls(MllpTransport.Tls);
        var tls = ClientTls();
        tls.RemoteCertificateValidationCallback = (_, _, _, _) => false;

        var ack = await TryExchange(server.PortOf(), tls);

        Assert.That(ack, Is.Null);
        Assert.That(server.Handler.Received, Is.Empty);
    }

    [Test]
    public async Task Server_Tls_RefusesPlainTextClients()
    {
        await using var server = await StartTls(MllpTransport.Tls);
        await using var plain = await RawMllpClient.ConnectAsync(server.PortOf());

        await plain.SendAsync(Hl7Samples.Message());
        var ack = await plain.ReadAckAsync(TimeSpan.FromSeconds(3));

        Assert.That(ack, Is.Null);
        Assert.That(server.Handler.Received, Is.Empty);
    }

    [Test]
    public async Task Server_MutualTls_ServesAClientWithATrustedCertificate()
    {
        await using var server = await StartTls(MllpTransport.MutualTls);
        using var clientCert = _pki.IssueClient();

        var ack = await TryExchange(server.PortOf(), ClientTls(clientCert));

        Assert.That(ack?.Code, Is.EqualTo(AckCode.AA));
    }

    [Test]
    public async Task Server_MutualTls_RejectsAClientWithoutACertificate()
    {
        await using var server = await StartTls(MllpTransport.MutualTls);

        var ack = await TryExchange(server.PortOf(), ClientTls());

        Assert.That(ack, Is.Null);
        Assert.That(server.Handler.Received, Is.Empty);
    }

    [Test]
    public async Task Server_MutualTls_RejectsAClientWhoseCertificateIsNotTrusted()
    {
        await using var server = await StartTls(MllpTransport.MutualTls);
        using var untrusted = TestPki.SelfSignedClient();

        var ack = await TryExchange(server.PortOf(), ClientTls(untrusted));

        Assert.That(ack, Is.Null);
        Assert.That(server.Handler.Received, Is.Empty);
    }

    [Test]
    public async Task Server_RequireClientCertificateOnTls_BehavesLikeMutualTls()
    {
        void Configure(MllpOptions o) => o.Partners["P"] = new MllpPartnerOptions
        {
            Listen = "127.0.0.1:0",
            CertificateRef = "server",
            RequireClientCertificate = true,
            Feeds = { ["Results"] = new MllpFeedOptions { Preset = "Results" } },
        };
        var certs = new StaticCertificateProvider(new Dictionary<string, X509Certificate2> { ["server"] = _serverCert });
        await using var server = await ServerHarness.StartAsync(Configure, certificates: certs, validator: _pki.Validator());

        var without = await TryExchange(server.PortOf(), ClientTls());

        Assert.That(without, Is.Null);
    }

    [Test]
    public void Server_TlsWithoutCertificateProvider_FailsToStart()
    {
        void Configure(MllpOptions o) => o.Partners["P"] = new MllpPartnerOptions
        {
            Listen = "127.0.0.1:0",
            CertificateRef = "server",
            Feeds = { ["Results"] = new MllpFeedOptions { Preset = "Results" } },
        };

        var ex = Assert.ThrowsAsync<InvalidOperationException>(async () => await ServerHarness.StartAsync(Configure));

        Assert.That(ex!.Message, Does.Contain("IMllpCertificateProvider"));
    }

    [Test]
    public void Server_TlsWithoutCertificateRef_FailsToStart()
    {
        void Configure(MllpOptions o) => o.Partners["P"] = new MllpPartnerOptions
        {
            Listen = "127.0.0.1:0",
            Feeds = { ["Results"] = new MllpFeedOptions { Preset = "Results" } },
        };

        var ex = Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await ServerHarness.StartAsync(Configure, certificates: new StaticCertificateProvider(new Dictionary<string, X509Certificate2>())));

        Assert.That(ex!.Message, Does.Contain("CertificateRef"));
    }

    [Test]
    public void Server_UnknownParserName_FailsToStart()
    {
        var ex = Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await ServerHarness.StartAsync(ServerHarness.PlainResults(f => f.Parser = "NoSuchParser")));

        Assert.That(ex!.Message, Does.Contain("NoSuchParser"));
    }
}
