using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using MedIO.Mllp.Acks;
using MedIO.Mllp.Configuration;
using MedIO.Mllp.IntegrationTests.Support;
using MedIO.Mllp.Security;

namespace MedIO.Mllp.IntegrationTests.Server;

[TestFixture]
public class MllpServerSecurityTests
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

    private string CaSubject => _pki.Ca.SubjectName.Name;

    private Task<ServerHarness> StartMutualTls(params MllpCertificateRule[] rules)
    {
        void Configure(MllpOptions o) => o.Partners["P"] = new MllpPartnerOptions
        {
            Listen = "127.0.0.1:0",
            Transport = MllpTransport.MutualTls,
            CertificateRef = "server",
            AllowedClientCertificates = [.. rules],
            Feeds = { ["Results"] = new MllpFeedOptions { Preset = "Results" } },
        };

        var certs = new StaticCertificateProvider(new Dictionary<string, X509Certificate2> { ["server"] = _serverCert });
        return ServerHarness.StartAsync(Configure, certificates: certs, validator: _pki.Validator());
    }

    private SslClientAuthenticationOptions ClientTls(X509Certificate2 clientCertificate) => new()
    {
        TargetHost = "127.0.0.1",
        EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
        ClientCertificates = [clientCertificate],
        CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
        RemoteCertificateValidationCallback = (_, cert, _, errors) =>
            _pki.Validator().Validate(cert is null ? null : new X509Certificate2(cert), null, errors, MllpTlsRole.Client),
    };

    private static async Task<ReceivedAck?> TryExchange(int port, SslClientAuthenticationOptions tls)
    {
        try
        {
            await using var client = await RawMllpClient.ConnectAsync(port, tls);
            await client.SendAsync(Hl7Samples.Message(controlId: "SEC-1"));
            return await client.ReadAckAsync();
        }
        catch (Exception ex) when (ex is AuthenticationException or System.IO.IOException or System.Net.Sockets.SocketException)
        {
            return null;
        }
    }

    private MllpCertificateRule Rule(string subject = "CN=test-client", string? issuer = null) => new() { Subject = subject, Issuer = issuer ?? CaSubject };

    [Test]
    public async Task Server_ClientCertificateOnTheAllowlist_IsServed()
    {
        await using var server = await StartMutualTls(Rule());
        using var client = _pki.IssueClient("CN=test-client");

        var ack = await TryExchange(server.PortOf(), ClientTls(client));

        Assert.That(ack?.Code, Is.EqualTo(AckCode.AA));
    }

    [Test]
    public async Task Server_ValidClientCertificateWithAnotherSubject_IsRefused()
    {
        await using var server = await StartMutualTls(Rule());
        using var client = _pki.IssueClient("CN=someone-else");
        using var metrics = new MetricsCollector();

        var ack = await TryExchange(server.PortOf(), ClientTls(client));

        Assert.Multiple(() =>
        {
            Assert.That(ack, Is.Null);
            Assert.That(server.Handler.Received, Is.Empty);
            Assert.That(metrics.Get("mllp.connections.denied"), Is.EqualTo(1));
            Assert.That(server.Logs.Lines, Has.Some.Contains("not on the allowlist"));
        });
    }

    [Test]
    public async Task Server_AllowedSubjectFromAnotherIssuer_IsRefused()
    {
        await using var server = await StartMutualTls(Rule(issuer: "CN=Some Other CA"));
        using var client = _pki.IssueClient("CN=test-client");

        var ack = await TryExchange(server.PortOf(), ClientTls(client));

        Assert.That(ack, Is.Null);
    }

    [Test]
    public async Task Server_RenewedClientCertificateWithTheSameSubjectAndIssuer_IsStillServed()
    {
        await using var server = await StartMutualTls(Rule());
        using var original = _pki.IssueClient("CN=test-client");
        using var renewed = _pki.IssueClient("CN=test-client");

        var before = await TryExchange(server.PortOf(), ClientTls(original));
        var after = await TryExchange(server.PortOf(), ClientTls(renewed));

        Assert.Multiple(() =>
        {
            Assert.That(original.Thumbprint, Is.Not.EqualTo(renewed.Thumbprint));
            Assert.That(before?.Code, Is.EqualTo(AckCode.AA));
            Assert.That(after?.Code, Is.EqualTo(AckCode.AA));
        });
    }

    [Test]
    public async Task Server_SeveralRules_AcceptsACertificateMatchingAny()
    {
        await using var server = await StartMutualTls(Rule("CN=other"), Rule("CN=test-client"));
        using var client = _pki.IssueClient("CN=test-client");

        var ack = await TryExchange(server.PortOf(), ClientTls(client));

        Assert.That(ack?.Code, Is.EqualTo(AckCode.AA));
    }

    [Test]
    public async Task Server_RemoteAddressInAllowedNetwork_IsServed()
    {
        await using var server = await ServerHarness.StartAsync(ServerHarness.PlainResults(f => f.AllowedRemoteNetworks = ["127.0.0.0/8"]));
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        await client.SendAsync(Hl7Samples.Message());
        var ack = await client.ReadAckAsync();

        Assert.That(ack?.Code, Is.EqualTo(AckCode.AA));
    }

    [Test]
    public async Task Server_RemoteAddressOutsideAllowedNetworks_IsClosedAtOnceWithoutReadingAnything()
    {
        await using var server = await ServerHarness.StartAsync(ServerHarness.PlainResults(f => f.AllowedRemoteNetworks = ["10.0.0.0/8", "192.168.0.0/16"]));
        using var metrics = new MetricsCollector();
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        var closed = await client.WaitForCloseAsync();
        await Task.Delay(100);

        Assert.Multiple(() =>
        {
            Assert.That(closed, Is.True);
            Assert.That(server.Handler.Received, Is.Empty);
            Assert.That(metrics.Get("mllp.connections.denied"), Is.EqualTo(1));
            Assert.That(server.Logs.Lines, Has.Some.Contains("not on the allowlist"));
        });
    }

    [Test]
    public async Task Server_DeniedConnection_DoesNotUseUpAConnectionSlot()
    {
        await using var server = await ServerHarness.StartAsync(ServerHarness.PlainResults(f => f.AllowedRemoteNetworks = ["10.0.0.0/8"], o => o.MaxConnections = 1));
        for (var i = 0; i < 5; i++)
        {
            await using var rejected = await RawMllpClient.ConnectAsync(server.PortOf());
            await rejected.WaitForCloseAsync();
        }

        Assert.That(server.Logs.Lines.Count(l => l.Contains("MaxConnections", StringComparison.Ordinal)), Is.Zero);
    }

    [Test]
    public async Task Server_RedactedDebugOff_LogsNoMessageStructure()
    {
        await using var server = await ServerHarness.StartAsync(ServerHarness.PlainResults());
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        await client.SendAsync(Hl7Samples.Message(patientId: "PHI-DBG-1"));
        await client.ReadAckAsync();

        Assert.That(server.Logs.Lines, Has.None.Contains("structure"));
    }

    [Test]
    public async Task Server_RedactedDebugOn_LogsSegmentsAndFieldCountsButNoValues()
    {
        await using var server = await ServerHarness.StartAsync(ServerHarness.PlainResults(root: o =>
        {
            o.RedactedDebug.Enabled = true;
            o.RedactedDebug.Duration = TimeSpan.FromMinutes(5);
        }));
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());

        await client.SendAsync(Hl7Samples.Message(patientId: "PHI-DBG-1"));
        await client.ReadAckAsync();

        var all = string.Join("\n", server.Logs.Lines);
        Assert.Multiple(() =>
        {
            Assert.That(all, Does.Contain("structure MSH:"));
            Assert.That(all, Does.Contain("PID:"));
            Assert.That(all, Does.Contain("Redacted debug logging is ON"));
            Assert.That(all, Does.Not.Contain("PHI-DBG-1"));
            Assert.That(all, Does.Not.Contain("TESTPATIENT"));
        });
    }

    [Test]
    public async Task Server_RedactedDebugWindowElapsed_StopsLoggingStructure()
    {
        await using var server = await ServerHarness.StartAsync(ServerHarness.PlainResults(root: o =>
        {
            o.RedactedDebug.Enabled = true;
            o.RedactedDebug.Duration = TimeSpan.FromMilliseconds(400);
        }));
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());
        await client.SendAsync(Hl7Samples.Message(controlId: "EARLY"));
        await client.ReadAckAsync();
        await Task.Delay(700);

        await client.SendAsync(Hl7Samples.Message(controlId: "LATE"));
        await client.ReadAckAsync();

        var structures = server.Logs.Lines.Where(l => l.Contains("structure", StringComparison.Ordinal)).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(structures, Has.Some.Contains("EARLY"));
            Assert.That(structures, Has.None.Contains("LATE"));
            Assert.That(server.Logs.Lines, Has.Some.Contains("Redacted debug logging has ended"));
        });
    }

    [Test]
    public async Task Client_RedactedDebugOn_LogsStructureWithoutValues()
    {
        await using var server = await ServerHarness.StartAsync(ServerHarness.PlainResults());
        await using var clients = ClientHarness.Create(ClientHarness.PlainTo(server.PortOf(), root: o => o.RedactedDebug.Enabled = true));

        await clients.Client().SendAsync(Hl7Samples.Message(controlId: "CD-1", patientId: "PHI-DBG-2"), CancellationToken.None);

        var all = string.Join("\n", clients.Logs.Lines);
        Assert.Multiple(() =>
        {
            Assert.That(all, Does.Contain("structure MSH:"));
            Assert.That(all, Does.Not.Contain("PHI-DBG-2"));
        });
    }
}
