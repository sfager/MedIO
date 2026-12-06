using MedIO.Mllp.Configuration;

namespace MedIO.Mllp.Tests.Configuration;

[TestFixture]
public class MllpServerSettingsTests
{
    private static MllpOptions Options(
        Action<MllpPartnerOptions>? partner = null,
        Action<MllpFeedOptions>? feed = null,
        Action<MllpFeedOptions>? secondFeed = null)
    {
        var first = new MllpFeedOptions { Preset = "Results" };
        feed?.Invoke(first);
        var p = new MllpPartnerOptions { Feeds = { ["Results"] = first } };
        if (secondFeed is not null)
        {
            var second = new MllpFeedOptions { Preset = "Orders" };
            secondFeed(second);
            p.Feeds["Orders"] = second;
        }

        partner?.Invoke(p);
        return new MllpOptions { Partners = { ["P"] = p } };
    }

    private static string Failures(MllpOptions options)
    {
        var result = new MllpOptionsValidator().Validate(null, options);
        return string.Join("\n", result.Failures ?? []);
    }

    [Test]
    public void Resolve_NoListenOrMatchSettings_AreUnset()
    {
        var settings = MllpSettingsResolver.Resolve(Options(), "P", "Results");

        Assert.Multiple(() =>
        {
            Assert.That(settings.Listen, Is.Null);
            Assert.That(settings.SendingApplication, Is.Null);
            Assert.That(settings.SendingFacility, Is.Null);
            Assert.That(settings.SendTimeout, Is.EqualTo(TimeSpan.FromSeconds(30)));
        });
    }

    [Test]
    public void Resolve_PartnerListenAndSender_AreInheritedByFeeds()
    {
        var options = Options(p => { p.Listen = "127.0.0.1:2575"; p.SendingApplication = "LAB"; p.SendingFacility = "MAIN"; });

        var settings = MllpSettingsResolver.Resolve(options, "P", "Results");

        Assert.Multiple(() =>
        {
            Assert.That(settings.Listen, Is.EqualTo(new MllpEndpoint("127.0.0.1", 2575)));
            Assert.That(settings.SendingApplication, Is.EqualTo("LAB"));
            Assert.That(settings.SendingFacility, Is.EqualTo("MAIN"));
        });
    }

    [Test]
    public void Resolve_FeedListen_OverridesPartnerListen()
    {
        var options = Options(p => p.Listen = "127.0.0.1:2575", f => f.Listen = "127.0.0.1:2600");

        var settings = MllpSettingsResolver.Resolve(options, "P", "Results");

        Assert.That(settings.Listen, Is.EqualTo(new MllpEndpoint("127.0.0.1", 2600)));
    }

    [Test]
    public void Validate_BadListen_Fails()
    {
        var options = Options(p => p.Listen = "host:99999");

        Assert.That(Failures(options), Does.Contain("Listen"));
    }

    [Test]
    public void Validate_FeedsSharingListenWithSameTransportSettings_Succeeds()
    {
        var options = Options(
            p => { p.Listen = "127.0.0.1:2575"; p.Transport = MllpTransport.PlainTcp; p.AllowPlainTcp = true; },
            f => f.SendingApplication = "A",
            f => f.SendingApplication = "B");

        Assert.That(Failures(options), Is.Empty);
    }

    [Test]
    public void Validate_FeedsSharingListenWithDifferentTransport_Fails()
    {
        var options = Options(
            p => { p.Listen = "127.0.0.1:2575"; p.AllowPlainTcp = true; },
            f => f.Transport = MllpTransport.PlainTcp,
            f => f.Transport = MllpTransport.Tls);

        Assert.That(Failures(options), Does.Contain("127.0.0.1:2575").And.Contain("Transport"));
    }

    [Test]
    public void Validate_FeedsSharingListenWithDifferentCertificateRef_Fails()
    {
        var options = Options(
            p => p.Listen = "127.0.0.1:2575",
            f => f.CertificateRef = "a",
            f => f.CertificateRef = "b");

        Assert.That(Failures(options), Does.Contain("CertificateRef"));
    }

    [Test]
    public void Validate_FeedsOnDifferentListens_MayDifferInTransport()
    {
        var options = Options(
            p => p.AllowPlainTcp = true,
            f => { f.Listen = "127.0.0.1:2575"; f.Transport = MllpTransport.PlainTcp; },
            f => f.Listen = "127.0.0.1:2576");

        Assert.That(Failures(options), Is.Empty);
    }

    [Test]
    public void Validate_NonPositiveSendTimeout_Fails()
    {
        var options = Options(p => p.SendTimeout = TimeSpan.Zero);

        Assert.That(Failures(options), Does.Contain("SendTimeout"));
    }

    [Test]
    public void Validate_RetryDelays_MustBePositiveAndBaseNotAboveMax()
    {
        var options = Options();
        options.RetryBaseDelay = TimeSpan.FromSeconds(5);
        options.RetryMaxDelay = TimeSpan.FromSeconds(1);

        Assert.That(Failures(options), Does.Contain("RetryBaseDelay"));
    }

    [Test]
    public void RetryDelays_Defaults_AreTwoHundredMillisecondsAndTenSeconds()
    {
        var options = new MllpOptions();

        Assert.Multiple(() =>
        {
            Assert.That(options.RetryBaseDelay, Is.EqualTo(TimeSpan.FromMilliseconds(200)));
            Assert.That(options.RetryMaxDelay, Is.EqualTo(TimeSpan.FromSeconds(10)));
        });
    }
}
