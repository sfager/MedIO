using MedIO.Mllp.Configuration;

namespace MedIO.Mllp.Tests.Configuration;

[TestFixture]
public class MllpSecuritySettingsTests
{
    private static MllpOptions Options(Action<MllpPartnerOptions>? partner = null, Action<MllpFeedOptions>? feed = null, Action<MllpFeedOptions>? secondFeed = null)
    {
        var first = new MllpFeedOptions { Preset = "Results" };
        feed?.Invoke(first);
        var p = new MllpPartnerOptions { Transport = MllpTransport.MutualTls, CertificateRef = "server", Feeds = { ["Results"] = first } };
        if (secondFeed is not null)
        {
            var second = new MllpFeedOptions { Preset = "Orders" };
            secondFeed(second);
            p.Feeds["Orders"] = second;
        }

        partner?.Invoke(p);
        return new MllpOptions { Partners = { ["P"] = p } };
    }

    private static string Failures(MllpOptions options) =>
        string.Join("\n", new MllpOptionsValidator().Validate(null, options).Failures ?? []);

    private static MllpCertificateRule Rule(string subject = "CN=lab", string issuer = "CN=CA") => new() { Subject = subject, Issuer = issuer };

    [Test]
    public void Resolve_NoAllowlists_AreEmpty()
    {
        var settings = MllpSettingsResolver.Resolve(Options(), "P", "Results");

        Assert.Multiple(() =>
        {
            Assert.That(settings.AllowedClientCertificates, Is.Empty);
            Assert.That(settings.AllowedRemoteNetworks, Is.Empty);
        });
    }

    [Test]
    public void Resolve_PartnerAllowlists_AreInheritedByFeeds()
    {
        var options = Options(p =>
        {
            p.AllowedRemoteNetworks = ["10.0.0.0/8"];
            p.AllowedClientCertificates = [Rule()];
        });

        var settings = MllpSettingsResolver.Resolve(options, "P", "Results");

        Assert.Multiple(() =>
        {
            Assert.That(settings.AllowedRemoteNetworks, Is.EqualTo(new[] { "10.0.0.0/8" }));
            Assert.That(settings.AllowedClientCertificates.Single().Subject, Is.EqualTo("CN=lab"));
        });
    }

    [Test]
    public void Resolve_FeedAllowlist_ReplacesThePartnerOne()
    {
        var options = Options(p => p.AllowedRemoteNetworks = ["10.0.0.0/8"], f => f.AllowedRemoteNetworks = ["192.168.1.0/24"]);

        var settings = MllpSettingsResolver.Resolve(options, "P", "Results");

        Assert.That(settings.AllowedRemoteNetworks, Is.EqualTo(new[] { "192.168.1.0/24" }));
    }

    [Test]
    public void Validate_ValidAllowlists_Pass()
    {
        var options = Options(p =>
        {
            p.AllowedRemoteNetworks = ["10.0.0.0/8", "203.0.113.7"];
            p.AllowedClientCertificates = [Rule("CN=lab.example.org, O=Example", "CN=Example CA")];
        });

        Assert.That(Failures(options), Is.Empty);
    }

    [Test]
    public void Validate_BadNetwork_FailsAndNamesTheEntry()
    {
        var failures = Failures(Options(p => p.AllowedRemoteNetworks = ["10.0.0.0/8", "banana"]));

        Assert.That(failures, Does.Contain("AllowedRemoteNetworks").And.Contain("banana"));
    }

    [TestCase(null, "CN=CA")]
    [TestCase("CN=lab", null)]
    [TestCase("", "CN=CA")]
    [TestCase("nonsense", "CN=CA")]
    public void Validate_RuleWithoutValidSubjectAndIssuer_Fails(string? subject, string? issuer)
    {
        var failures = Failures(Options(p => p.AllowedClientCertificates = [Rule(subject!, issuer!)]));

        Assert.That(failures, Does.Contain("AllowedClientCertificates[0]"));
    }

    [Test]
    public void Validate_CertificateRulesWithoutClientCertificates_Fails()
    {
        var options = Options(p =>
        {
            p.Transport = MllpTransport.Tls;
            p.AllowedClientCertificates = [Rule()];
        });

        Assert.That(Failures(options), Does.Contain("MutualTls or RequireClientCertificate"));
    }

    [Test]
    public void Validate_CertificateRulesWithRequireClientCertificate_Passes()
    {
        var options = Options(p =>
        {
            p.Transport = MllpTransport.Tls;
            p.RequireClientCertificate = true;
            p.AllowedClientCertificates = [Rule()];
        });

        Assert.That(Failures(options), Is.Empty);
    }

    [Test]
    public void Validate_FeedsOnOneListenerWithDifferentNetworks_Fails()
    {
        var options = Options(
            p => p.Listen = "0.0.0.0:2575",
            f => f.AllowedRemoteNetworks = ["10.0.0.0/8"],
            f => f.AllowedRemoteNetworks = ["192.168.0.0/16"]);

        Assert.That(Failures(options), Does.Contain("AllowedRemoteNetworks").And.Contain("must agree"));
    }

    [Test]
    public void Validate_FeedsOnOneListenerWithDifferentCertificateRules_Fails()
    {
        var options = Options(
            p => p.Listen = "0.0.0.0:2575",
            f => f.AllowedClientCertificates = [Rule("CN=a")],
            f => f.AllowedClientCertificates = [Rule("CN=b")]);

        Assert.That(Failures(options), Does.Contain("AllowedClientCertificates").And.Contain("must agree"));
    }

    [Test]
    public void Validate_FeedsOnOneListenerWithTheSameRulesInAnotherOrder_Passes()
    {
        var options = Options(
            p => p.Listen = "0.0.0.0:2575",
            f => f.AllowedRemoteNetworks = ["10.0.0.0/8", "192.168.0.0/16"],
            f => f.AllowedRemoteNetworks = ["192.168.0.0/16", "10.0.0.0/8"]);

        Assert.That(Failures(options), Is.Empty);
    }

    [Test]
    public void RedactedDebug_Default_IsOffWithAFifteenMinuteWindow()
    {
        var options = new MllpOptions();

        Assert.Multiple(() =>
        {
            Assert.That(options.RedactedDebug.Enabled, Is.False);
            Assert.That(options.RedactedDebug.Duration, Is.EqualTo(TimeSpan.FromMinutes(15)));
        });
    }

    [TestCase(0)]
    [TestCase(-5)]
    [TestCase(25 * 60)]
    public void Validate_RedactedDebugDurationOutOfRange_Fails(int minutes)
    {
        var options = Options();
        options.RedactedDebug.Enabled = true;
        options.RedactedDebug.Duration = TimeSpan.FromMinutes(minutes);

        Assert.That(Failures(options), Does.Contain("RedactedDebug:Duration"));
    }

    [Test]
    public void Validate_RedactedDebugDurationOfOneDay_Passes()
    {
        var options = Options();
        options.RedactedDebug.Enabled = true;
        options.RedactedDebug.Duration = TimeSpan.FromHours(24);

        Assert.That(Failures(options), Is.Empty);
    }
}
