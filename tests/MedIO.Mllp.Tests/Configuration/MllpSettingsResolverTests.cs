using MedIO.Mllp.Configuration;

namespace MedIO.Mllp.Tests.Configuration;

[TestFixture]
public class MllpSettingsResolverTests
{
    private const int OneMiB = 1024 * 1024;

    private static MllpOptions OneFeed(string? preset, Action<MllpPartnerOptions>? partner = null, Action<MllpFeedOptions>? feed = null)
    {
        var feedOptions = new MllpFeedOptions { Preset = preset };
        feed?.Invoke(feedOptions);
        var partnerOptions = new MllpPartnerOptions { Feeds = { ["Feed"] = feedOptions } };
        partner?.Invoke(partnerOptions);
        return new MllpOptions { Partners = { ["Partner"] = partnerOptions } };
    }

    private static MllpFeedSettings Resolve(MllpOptions options) => MllpSettingsResolver.Resolve(options, "Partner", "Feed");

    [TestCase("Adt", 1, PartitionKeyField.Pid3, "ADT^*")]
    [TestCase("Orders", 2, PartitionKeyField.Pid3, "ORM,OML")]
    [TestCase("Results", 2, PartitionKeyField.Pid3, "ORU")]
    [TestCase("Scheduling", 2, PartitionKeyField.Pid3, "SIU")]
    [TestCase("Charges", 2, PartitionKeyField.Pv119, "DFT")]
    [TestCase("Immunizations", 2, PartitionKeyField.Pid3, "VXU")]
    [TestCase("MasterFiles", 1, PartitionKeyField.None, "MFN")]
    [TestCase("Custom", 1, PartitionKeyField.Pid3, "*")]
    public void Resolve_BuiltInPreset_AppliesItsDesignTableValues(string preset, int connections, PartitionKeyField key, string messageTypes)
    {
        var settings = Resolve(OneFeed(preset));

        Assert.Multiple(() =>
        {
            Assert.That(settings.PresetName, Is.EqualTo(preset));
            Assert.That(settings.Connections, Is.EqualTo(connections));
            Assert.That(settings.PartitionKey, Is.EqualTo(key));
            Assert.That(settings.MessageTypes, Is.EqualTo(messageTypes.Split(',')));
            Assert.That(settings.MaxMessageBytes, Is.EqualTo(OneMiB));
            Assert.That(settings.Store, Is.EqualTo("None"));
            Assert.That(settings.AckMode, Is.EqualTo(MllpAckMode.Original));
            Assert.That(settings.Transport, Is.EqualTo(MllpTransport.Tls));
        });
    }

    [Test]
    public void Resolve_NoPresetNamed_UsesCustomPreset()
    {
        var settings = Resolve(OneFeed(preset: null));

        Assert.That(settings.PresetName, Is.EqualTo("Custom"));
    }

    [Test]
    public void Resolve_PresetNameInDifferentCase_FindsThePreset()
    {
        var settings = Resolve(OneFeed("results"));

        Assert.Multiple(() =>
        {
            Assert.That(settings.PresetName, Is.EqualTo("Results"));
            Assert.That(settings.Connections, Is.EqualTo(2));
        });
    }

    [Test]
    public void Resolve_CustomPreset_NoOverrides_HasLibraryDefaults()
    {
        var settings = Resolve(OneFeed("Custom"));

        Assert.Multiple(() =>
        {
            Assert.That(settings.Parser, Is.EqualTo("MshOnly"));
            Assert.That(settings.Store, Is.EqualTo("None"));
            Assert.That(settings.Encoding, Is.EqualTo(MessageEncoding.Utf8));
            Assert.That(settings.MllpRelease2, Is.False);
            Assert.That(settings.AllowPlainTcp, Is.False);
            Assert.That(settings.RequireClientCertificate, Is.False);
            Assert.That(settings.HandlerTimeout, Is.EqualTo(TimeSpan.FromSeconds(30)));
            Assert.That(settings.IdleReadTimeout, Is.EqualTo(TimeSpan.FromMinutes(10)));
            Assert.That(settings.ConnectTimeout, Is.EqualTo(TimeSpan.FromSeconds(10)));
            Assert.That(settings.AckTimeout, Is.EqualTo(TimeSpan.FromSeconds(30)));
            Assert.That(settings.MaxRetries, Is.EqualTo(5));
            Assert.That(settings.Endpoint, Is.Null);
        });
    }

    [Test]
    public void Resolve_PartnerSetting_OverridesPreset()
    {
        var settings = Resolve(OneFeed("Results", partner: p => p.Connections = 3));

        Assert.That(settings.Connections, Is.EqualTo(3));
    }

    [Test]
    public void Resolve_FeedSetting_OverridesPartnerAndPreset()
    {
        var settings = Resolve(OneFeed("Results", partner: p => p.Connections = 3, feed: f => f.Connections = 1));

        Assert.That(settings.Connections, Is.EqualTo(1));
    }

    [Test]
    public void Resolve_FeedLeavesSettingUnset_InheritsFromPartner()
    {
        var settings = Resolve(OneFeed("Results", partner: p => { p.Transport = MllpTransport.MutualTls; p.CertificateRef = "cert-a"; }));

        Assert.Multiple(() =>
        {
            Assert.That(settings.Transport, Is.EqualTo(MllpTransport.MutualTls));
            Assert.That(settings.CertificateRef, Is.EqualTo("cert-a"));
        });
    }

    [Test]
    public void Resolve_PartnerEndpointWithoutPort_UsesDefaultPort2575()
    {
        var settings = Resolve(OneFeed("Adt", partner: p => p.Endpoint = "mllp.example"));

        Assert.That(settings.Endpoint, Is.EqualTo(new MllpEndpoint("mllp.example", 2575)));
    }

    [Test]
    public void Resolve_FeedEndpoint_OverridesPartnerEndpoint()
    {
        var settings = Resolve(OneFeed("Adt", partner: p => p.Endpoint = "mllp.example:2575", feed: f => f.Endpoint = "mllp.example:2600"));

        Assert.That(settings.Endpoint, Is.EqualTo(new MllpEndpoint("mllp.example", 2600)));
    }

    [Test]
    public void Resolve_FeedSetsEveryLayeredSetting_AllAppearInResolvedSettings()
    {
        var settings = Resolve(OneFeed("Custom", feed: f =>
        {
            f.Transport = MllpTransport.PlainTcp;
            f.AllowPlainTcp = true;
            f.RequireClientCertificate = true;
            f.CertificateRef = "c";
            f.AckMode = MllpAckMode.Enhanced;
            f.MllpRelease2 = true;
            f.Parser = "NHapi";
            f.Store = "Sql";
            f.Encoding = MessageEncoding.Windows1252;
            f.PartitionKey = PartitionKeyField.Pv119;
            f.Connections = 2;
            f.MaxMessageBytes = 2048;
            f.HandlerTimeout = TimeSpan.FromSeconds(1);
            f.IdleReadTimeout = TimeSpan.FromSeconds(2);
            f.ConnectTimeout = TimeSpan.FromSeconds(3);
            f.AckTimeout = TimeSpan.FromSeconds(4);
            f.MaxRetries = 9;
        }));

        Assert.Multiple(() =>
        {
            Assert.That(settings.Transport, Is.EqualTo(MllpTransport.PlainTcp));
            Assert.That(settings.AllowPlainTcp, Is.True);
            Assert.That(settings.RequireClientCertificate, Is.True);
            Assert.That(settings.CertificateRef, Is.EqualTo("c"));
            Assert.That(settings.AckMode, Is.EqualTo(MllpAckMode.Enhanced));
            Assert.That(settings.MllpRelease2, Is.True);
            Assert.That(settings.Parser, Is.EqualTo("NHapi"));
            Assert.That(settings.Store, Is.EqualTo("Sql"));
            Assert.That(settings.Encoding, Is.EqualTo(MessageEncoding.Windows1252));
            Assert.That(settings.PartitionKey, Is.EqualTo(PartitionKeyField.Pv119));
            Assert.That(settings.Connections, Is.EqualTo(2));
            Assert.That(settings.MaxMessageBytes, Is.EqualTo(2048));
            Assert.That(settings.HandlerTimeout, Is.EqualTo(TimeSpan.FromSeconds(1)));
            Assert.That(settings.IdleReadTimeout, Is.EqualTo(TimeSpan.FromSeconds(2)));
            Assert.That(settings.ConnectTimeout, Is.EqualTo(TimeSpan.FromSeconds(3)));
            Assert.That(settings.AckTimeout, Is.EqualTo(TimeSpan.FromSeconds(4)));
            Assert.That(settings.MaxRetries, Is.EqualTo(9));
        });
    }

    [Test]
    public void Resolve_CustomerPreset_IsUsedByName()
    {
        var options = OneFeed("MyPreset");
        options.Presets["MyPreset"] = new MllpPresetOptions { Connections = 3, PartitionKey = PartitionKeyField.Pv119, MessageTypes = { "ZZZ" } };

        var settings = Resolve(options);

        Assert.Multiple(() =>
        {
            Assert.That(settings.PresetName, Is.EqualTo("MyPreset"));
            Assert.That(settings.Connections, Is.EqualTo(3));
            Assert.That(settings.PartitionKey, Is.EqualTo(PartitionKeyField.Pv119));
            Assert.That(settings.MessageTypes, Is.EqualTo(new[] { "ZZZ" }));
        });
    }

    [Test]
    public void Resolve_CustomerPresetWithoutMessageTypes_MatchesAnyType()
    {
        var options = OneFeed("MyPreset");
        options.Presets["MyPreset"] = new MllpPresetOptions();

        var settings = Resolve(options);

        Assert.That(settings.MessageTypes, Is.EqualTo(new[] { "*" }));
    }

    [Test]
    public void Resolve_UnknownPreset_ThrowsWithoutLeakingAnything()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => Resolve(OneFeed("Nope")));

        Assert.That(ex!.Message, Does.Contain("Nope"));
    }

    [Test]
    public void Resolve_UnknownFeed_Throws()
    {
        Assert.Throws<KeyNotFoundException>(() => MllpSettingsResolver.Resolve(OneFeed("Adt"), "Partner", "Missing"));
    }

    [Test]
    public void ResolveAll_TwoPartners_ReturnsEveryFeed()
    {
        var options = new MllpOptions
        {
            Partners =
            {
                ["A"] = new MllpPartnerOptions { Feeds = { ["Adt"] = new MllpFeedOptions { Preset = "Adt" }, ["Res"] = new MllpFeedOptions { Preset = "Results" } } },
                ["B"] = new MllpPartnerOptions { Feeds = { ["Orders"] = new MllpFeedOptions { Preset = "Orders" } } },
            },
        };

        var all = MllpSettingsResolver.ResolveAll(options);

        Assert.That(all.Select(s => $"{s.PartnerName}/{s.FeedName}"), Is.EquivalentTo(new[] { "A/Adt", "A/Res", "B/Orders" }));
    }

    [Test]
    public void Describe_ResolvedSettings_ListsTheEffectiveValues()
    {
        var settings = Resolve(OneFeed("Results", partner: p => p.Endpoint = "mllp.example:2575", feed: f => f.Store = "Sql"));

        var text = settings.Describe();

        Assert.That(text, Does.Contain("Preset=Results").And.Contain("Store=Sql").And.Contain("Connections=2").And.Contain("Endpoint=mllp.example:2575"));
    }
}
