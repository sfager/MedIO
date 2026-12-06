using MedIO.Mllp.Acks;
using MedIO.Mllp.Configuration;
using MedIO.Mllp.Parsing;

namespace MedIO.Mllp.Tests.Acks;

[TestFixture]
public class AckPlanTests
{
    private static MllpFeedSettings Feed(MllpAckMode mode, bool release2 = false)
    {
        return MllpSettingsResolver.Resolve(
            new MllpOptions
            {
                Partners =
                {
                    ["P"] = new MllpPartnerOptions
                    {
                        Listen = "127.0.0.1:0",
                        Transport = MllpTransport.PlainTcp,
                        AllowPlainTcp = true,
                        Feeds = { ["F"] = new MllpFeedOptions { Preset = "Results", AckMode = mode, MllpRelease2 = release2 } },
                    },
                },
            },
            "P",
            "F");
    }

    private static Hl7Header Header(string accept, string application) =>
        new MshOnlyParser().ParseHeader($"MSH|^~\\&|A|B|C|D|20260101||ADT^A01|C1|P|2.5.1|||{accept}|{application}\r");

    [Test]
    public void For_OriginalFeed_IgnoresMsh15AndMsh16()
    {
        var plan = AckPlan.For(Feed(MllpAckMode.Original), Header("AL", "AL"));

        Assert.That(plan.Enhanced, Is.False);
    }

    [Test]
    public void For_EnhancedFeedAndBothFieldsBlank_IsOriginalMode()
    {
        var plan = AckPlan.For(Feed(MllpAckMode.Enhanced), Header("", ""));

        Assert.That(plan.Enhanced, Is.False);
    }

    [Test]
    public void For_EnhancedFeedAndOneFieldSet_IsEnhancedAndABlankFieldMeansNever()
    {
        var plan = AckPlan.For(Feed(MllpAckMode.Enhanced), Header("AL", ""));

        Assert.Multiple(() =>
        {
            Assert.That(plan.Enhanced, Is.True);
            Assert.That(plan.Commit, Is.EqualTo(AckCondition.Always));
            Assert.That(plan.Application, Is.EqualTo(AckCondition.Never));
        });
    }

    [Test]
    public void For_Release2Setting_IsCarriedThrough()
    {
        Assert.Multiple(() =>
        {
            Assert.That(AckPlan.For(Feed(MllpAckMode.Original, release2: true), Header("", "")).Release2, Is.True);
            Assert.That(AckPlan.For(Feed(MllpAckMode.Original), Header("", "")).Release2, Is.False);
        });
    }

    [TestCase("AL", AckCode.CA, true)]
    [TestCase("AL", AckCode.CE, true)]
    [TestCase("AL", AckCode.CR, true)]
    [TestCase("NE", AckCode.CA, false)]
    [TestCase("NE", AckCode.CR, false)]
    [TestCase("SU", AckCode.CA, true)]
    [TestCase("SU", AckCode.CE, false)]
    [TestCase("SU", AckCode.CR, false)]
    [TestCase("ER", AckCode.CA, false)]
    [TestCase("ER", AckCode.CE, true)]
    [TestCase("ER", AckCode.CR, true)]
    public void WantsCommit_FollowsMsh15(string msh15, AckCode code, bool expected)
    {
        var plan = AckPlan.For(Feed(MllpAckMode.Enhanced), Header(msh15, "AL"));

        Assert.That(plan.WantsCommit(code), Is.EqualTo(expected));
    }

    [TestCase("AL", AckCode.AA, true)]
    [TestCase("AL", AckCode.AE, true)]
    [TestCase("NE", AckCode.AA, false)]
    [TestCase("SU", AckCode.AA, true)]
    [TestCase("SU", AckCode.AE, false)]
    [TestCase("SU", AckCode.AR, false)]
    [TestCase("ER", AckCode.AA, false)]
    [TestCase("ER", AckCode.AE, true)]
    [TestCase("ER", AckCode.AR, true)]
    public void WantsApplication_FollowsMsh16(string msh16, AckCode code, bool expected)
    {
        var plan = AckPlan.For(Feed(MllpAckMode.Enhanced), Header("AL", msh16));

        Assert.That(plan.WantsApplication(code), Is.EqualTo(expected));
    }

    [Test]
    public void For_UnrecognisedValue_MeansAlways()
    {
        var plan = AckPlan.For(Feed(MllpAckMode.Enhanced), Header("XX", "AL"));

        Assert.That(plan.Commit, Is.EqualTo(AckCondition.Always));
    }
}
