using MedIO.Mllp.Configuration;
using MedIO.Mllp.Parsing;
using MedIO.Mllp.Server;

namespace MedIO.Mllp.Tests.Server;

[TestFixture]
public class MllpFeedRouterTests
{
    private const string Enc = @"^~\&";

    private static Hl7Header Header(string type, string app = "LAB", string facility = "MAIN") =>
        new MshOnlyParser().ParseHeader($"MSH|{Enc}|{app}|{facility}|R|F|2026||{type}|C1|P|2.5\r");

    private static MllpFeedSettings Feed(string name, string preset, string? app = null, string? facility = null, string partner = "P")
    {
        var options = new MllpOptions
        {
            Partners =
            {
                [partner] = new MllpPartnerOptions
                {
                    Feeds = { [name] = new MllpFeedOptions { Preset = preset, SendingApplication = app, SendingFacility = facility } },
                },
            },
        };
        return MllpSettingsResolver.Resolve(options, partner, name);
    }

    [TestCase("ORU^R01^ORU_R01", "Results")]
    [TestCase("ADT^A01^ADT_A01", "Adt")]
    [TestCase("ADT^A40", "Adt")]
    [TestCase("ORM^O01", "Orders")]
    [TestCase("OML^O21", "Orders")]
    [TestCase("ORU", "Results")]
    public void Match_PresetMessageTypes_RoutesToTheMatchingFeed(string type, string expected)
    {
        var router = new MllpFeedRouter([Feed("Adt", "Adt"), Feed("Orders", "Orders"), Feed("Results", "Results")]);

        var match = router.Match(Header(type));

        Assert.That(match?.FeedName, Is.EqualTo(expected));
    }

    [Test]
    public void Match_NoFeedCoversTheType_ReturnsNull()
    {
        var router = new MllpFeedRouter([Feed("Adt", "Adt"), Feed("Results", "Results")]);

        Assert.That(router.Match(Header("SIU^S12")), Is.Null);
    }

    [Test]
    public void Match_EmptyMessageType_OnlyAnyTypeFeedsMatch()
    {
        var router = new MllpFeedRouter([Feed("Adt", "Adt")]);

        Assert.That(router.Match(Header("")), Is.Null);
    }

    [Test]
    public void Match_CustomPresetCoversAnyType()
    {
        var router = new MllpFeedRouter([Feed("Anything", "Custom")]);

        Assert.That(router.Match(Header("ZZZ^Z01"))?.FeedName, Is.EqualTo("Anything"));
    }

    [Test]
    public void Match_SenderConstraint_PicksTheFeedWhoseSenderMatches()
    {
        var router = new MllpFeedRouter([Feed("LabA", "Results", app: "LABA", partner: "A"), Feed("LabB", "Results", app: "LABB", partner: "B")]);

        Assert.Multiple(() =>
        {
            Assert.That(router.Match(Header("ORU^R01", app: "LABA"))?.PartnerName, Is.EqualTo("A"));
            Assert.That(router.Match(Header("ORU^R01", app: "LABB"))?.PartnerName, Is.EqualTo("B"));
            Assert.That(router.Match(Header("ORU^R01", app: "OTHER")), Is.Null);
        });
    }

    [Test]
    public void Match_SenderConstraint_IgnoresCaseAndUsesFirstComponent()
    {
        var router = new MllpFeedRouter([Feed("Lab", "Results", app: "laba", facility: "main")]);

        var match = router.Match(Header("ORU^R01", app: "LABA^1.2.3^ISO", facility: "MAIN^x"));

        Assert.That(match, Is.Not.Null);
    }

    [Test]
    public void Match_ApplicationAndFacilityBothRequired()
    {
        var router = new MllpFeedRouter([Feed("Lab", "Results", app: "LAB", facility: "NORTH")]);

        Assert.That(router.Match(Header("ORU^R01", app: "LAB", facility: "SOUTH")), Is.Null);
    }

    [Test]
    public void Match_ConstrainedFeedBeatsUnconstrainedFeed()
    {
        var router = new MllpFeedRouter([Feed("Any", "Results", partner: "A"), Feed("Lab", "Results", app: "LAB", partner: "B")]);

        Assert.That(router.Match(Header("ORU^R01", app: "LAB"))?.PartnerName, Is.EqualTo("B"));
    }

    [Test]
    public void Match_UnconstrainedFeedStillServesOtherSenders()
    {
        var router = new MllpFeedRouter([Feed("Any", "Results", partner: "A"), Feed("Lab", "Results", app: "LAB", partner: "B")]);

        Assert.That(router.Match(Header("ORU^R01", app: "ELSE"))?.PartnerName, Is.EqualTo("A"));
    }

    [Test]
    public void Match_ExactTypeBeatsCodeOnlyBeatsAny()
    {
        var options = new MllpOptions();
        options.Presets["Exact"] = new MllpPresetOptions { MessageTypes = { "ORU^R01" } };
        options.Presets["Code"] = new MllpPresetOptions { MessageTypes = { "ORU" } };
        options.Partners["P"] = new MllpPartnerOptions
        {
            Feeds =
            {
                ["Any"] = new MllpFeedOptions { Preset = "Custom" },
                ["Code"] = new MllpFeedOptions { Preset = "Code" },
                ["Exact"] = new MllpFeedOptions { Preset = "Exact" },
            },
        };
        var router = new MllpFeedRouter(MllpSettingsResolver.ResolveAll(options));

        Assert.Multiple(() =>
        {
            Assert.That(router.Match(Header("ORU^R01"))?.FeedName, Is.EqualTo("Exact"));
            Assert.That(router.Match(Header("ORU^R03"))?.FeedName, Is.EqualTo("Code"));
            Assert.That(router.Match(Header("ADT^A01"))?.FeedName, Is.EqualTo("Any"));
        });
    }

    [Test]
    public void Match_TypeComparisonIgnoresCase()
    {
        var router = new MllpFeedRouter([Feed("Results", "Results")]);

        Assert.That(router.Match(Header("oru^r01")), Is.Not.Null);
    }
}
