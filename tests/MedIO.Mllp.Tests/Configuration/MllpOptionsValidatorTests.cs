using MedIO.Mllp.Configuration;
using Microsoft.Extensions.Options;

namespace MedIO.Mllp.Tests.Configuration;

[TestFixture]
public class MllpOptionsValidatorTests
{
    private static MllpOptions Valid() => new()
    {
        Partners =
        {
            ["LabCorp"] = new MllpPartnerOptions
            {
                Endpoint = "mllp.labcorp.example:2575",
                Transport = MllpTransport.MutualTls,
                CertificateRef = "labcorp-cert",
                Feeds =
                {
                    ["Results"] = new MllpFeedOptions { Preset = "Results", Store = "Sql", Connections = 3 },
                    ["Orders"] = new MllpFeedOptions { Preset = "Orders" },
                },
            },
        },
    };

    private static ValidateOptionsResult Validate(MllpOptions options) => new MllpOptionsValidator().Validate(null, options);

    private static MllpFeedOptions Feed(MllpOptions options) => options.Partners["LabCorp"].Feeds["Results"];

    private static string Failures(ValidateOptionsResult result) => string.Join("\n", result.Failures ?? []);

    [Test]
    public void Validate_DesignSampleConfiguration_Succeeds()
    {
        var result = Validate(Valid());

        Assert.That(result.Succeeded, Is.True, Failures(result));
    }

    [Test]
    public void Validate_NoPartners_Succeeds()
    {
        Assert.That(Validate(new MllpOptions()).Succeeded, Is.True);
    }

    [TestCase(0)]
    [TestCase(4)]
    [TestCase(-1)]
    public void Validate_ConnectionsOutsideOneToThree_Fails(int connections)
    {
        var options = Valid();
        Feed(options).Connections = connections;

        var result = Validate(options);

        Assert.Multiple(() =>
        {
            Assert.That(result.Failed, Is.True);
            Assert.That(Failures(result), Does.Contain("LabCorp").And.Contain("Results").And.Contain("Connections"));
        });
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public void Validate_ConnectionsOneToThree_Succeeds(int connections)
    {
        var options = Valid();
        Feed(options).Connections = connections;

        Assert.That(Validate(options).Succeeded, Is.True);
    }

    [Test]
    public void Validate_MultipleConnectionsWithoutPartitionKey_Fails()
    {
        var options = Valid();
        Feed(options).PartitionKey = PartitionKeyField.None;

        var result = Validate(options);

        Assert.That(Failures(result), Does.Contain("PartitionKey"));
    }

    [Test]
    public void Validate_SingleConnectionWithoutPartitionKey_Succeeds()
    {
        var options = Valid();
        options.Partners["LabCorp"].Feeds["Orders"] = new MllpFeedOptions { Preset = "MasterFiles" };

        Assert.That(Validate(options).Succeeded, Is.True);
    }

    [Test]
    public void Validate_PlainTcpWithoutAllowPlainTcp_Fails()
    {
        var options = Valid();
        Feed(options).Transport = MllpTransport.PlainTcp;

        Assert.That(Failures(Validate(options)), Does.Contain("AllowPlainTcp"));
    }

    [Test]
    public void Validate_PlainTcpWithAllowPlainTcp_Succeeds()
    {
        var options = Valid();
        Feed(options).Transport = MllpTransport.PlainTcp;
        Feed(options).AllowPlainTcp = true;

        Assert.That(Validate(options).Succeeded, Is.True);
    }

    [Test]
    public void Validate_AllowPlainTcpOnPartnerWithTlsFeed_Succeeds()
    {
        var options = Valid();
        options.Partners["LabCorp"].AllowPlainTcp = true;

        Assert.That(Validate(options).Succeeded, Is.True);
    }

    [Test]
    public void Validate_MutualTlsWithoutCertificateRef_Fails()
    {
        var options = Valid();
        options.Partners["LabCorp"].CertificateRef = null;

        Assert.That(Failures(Validate(options)), Does.Contain("CertificateRef"));
    }

    [Test]
    public void Validate_UnknownPreset_FailsNamingThePreset()
    {
        var options = Valid();
        Feed(options).Preset = "Nonexistent";

        Assert.That(Failures(Validate(options)), Does.Contain("Nonexistent"));
    }

    [TestCase("host:abc")]
    [TestCase("host:70000")]
    [TestCase("")]
    public void Validate_BadEndpoint_Fails(string endpoint)
    {
        var options = Valid();
        options.Partners["LabCorp"].Endpoint = endpoint;

        Assert.That(Failures(Validate(options)), Does.Contain("Endpoint"));
    }

    [TestCase(0)]
    [TestCase(-5)]
    public void Validate_NonPositiveMaxMessageBytes_Fails(int bytes)
    {
        var options = Valid();
        Feed(options).MaxMessageBytes = bytes;

        Assert.That(Failures(Validate(options)), Does.Contain("MaxMessageBytes"));
    }

    [Test]
    public void Validate_NonPositiveTimeout_Fails()
    {
        var options = Valid();
        options.Partners["LabCorp"].AckTimeout = TimeSpan.Zero;
        Feed(options).HandlerTimeout = TimeSpan.FromSeconds(-1);

        var failures = Failures(Validate(options));

        Assert.That(failures, Does.Contain("AckTimeout").And.Contain("HandlerTimeout"));
    }

    [Test]
    public void Validate_NegativeMaxRetries_Fails()
    {
        var options = Valid();
        Feed(options).MaxRetries = -1;

        Assert.That(Failures(Validate(options)), Does.Contain("MaxRetries"));
    }

    [Test]
    public void Validate_ZeroMaxRetries_Succeeds()
    {
        var options = Valid();
        Feed(options).MaxRetries = 0;

        Assert.That(Validate(options).Succeeded, Is.True);
    }

    [Test]
    public void Validate_UndefinedEnumValue_Fails()
    {
        var options = Valid();
        Feed(options).AckMode = (MllpAckMode)99;

        Assert.That(Failures(Validate(options)), Does.Contain("AckMode"));
    }

    [Test]
    public void Validate_BlankParserOrStoreName_Fails()
    {
        var options = Valid();
        Feed(options).Parser = " ";
        Feed(options).Store = "";

        var failures = Failures(Validate(options));

        Assert.That(failures, Does.Contain("Parser").And.Contain("Store"));
    }

    [Test]
    public void Validate_CustomerPresetNamedLikeBuiltIn_Fails()
    {
        var options = Valid();
        options.Presets["adt"] = new MllpPresetOptions();

        Assert.That(Failures(Validate(options)), Does.Contain("adt"));
    }

    [Test]
    public void Validate_CustomerPresetWithBadValue_Fails()
    {
        var options = Valid();
        options.Presets["Mine"] = new MllpPresetOptions { Connections = 9 };

        Assert.That(Failures(Validate(options)), Does.Contain("Mine").And.Contain("Connections"));
    }

    [TestCase(0)]
    [TestCase(-1)]
    public void Validate_NonPositiveMaxConnections_Fails(int max)
    {
        var options = Valid();
        options.MaxConnections = max;

        Assert.That(Failures(Validate(options)), Does.Contain("MaxConnections"));
    }

    [Test]
    public void Validate_NonPositiveHostTimings_Fails()
    {
        var options = Valid();
        options.ShutdownGracePeriod = TimeSpan.Zero;
        options.CertificateRefreshInterval = TimeSpan.Zero;
        options.DedupeWindow = TimeSpan.Zero;

        var failures = Failures(Validate(options));

        Assert.That(failures, Does.Contain("ShutdownGracePeriod").And.Contain("CertificateRefreshInterval").And.Contain("DedupeWindow"));
    }

    [Test]
    public void Validate_SeveralProblems_ReportsAllOfThem()
    {
        var options = Valid();
        Feed(options).Connections = 9;
        Feed(options).MaxMessageBytes = 0;
        options.MaxConnections = 0;

        var result = Validate(options);

        Assert.That(result.Failures!.Count(), Is.GreaterThanOrEqualTo(3));
    }

    [Test]
    public void Validate_FeedWithNoPartnerNameOrBlankKey_Fails()
    {
        var options = Valid();
        options.Partners[" "] = new MllpPartnerOptions();

        Assert.That(Validate(options).Failed, Is.True);
    }
}
