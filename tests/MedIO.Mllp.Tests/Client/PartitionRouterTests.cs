using MedIO.Mllp.Client;

namespace MedIO.Mllp.Tests.Client;

[TestFixture]
public class PartitionRouterTests
{
    [Test]
    public void Select_SingleConnection_AlwaysZero()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PartitionRouter.Select("anything", 1), Is.Zero);
            Assert.That(PartitionRouter.Select(null, 1), Is.Zero);
        });
    }

    [Test]
    public void Select_NoKey_UsesConnectionZero()
    {
        Assert.That(PartitionRouter.Select(null, 3), Is.Zero);
    }

    [Test]
    public void Select_SameKey_AlwaysSameConnection()
    {
        var first = PartitionRouter.Select("PAT-0042", 3);

        Assert.That(Enumerable.Range(0, 100).Select(_ => PartitionRouter.Select("PAT-0042", 3)), Has.All.EqualTo(first));
    }

    [TestCase(2)]
    [TestCase(3)]
    public void Select_ManyKeys_StaysInRangeAndUsesEveryConnection(int connections)
    {
        var picks = Enumerable.Range(0, 300).Select(i => PartitionRouter.Select($"PAT-{i:D4}", connections)).ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(picks, Has.All.InRange(0, connections - 1));
            Assert.That(picks.Distinct().Count(), Is.EqualTo(connections));
            Assert.That(picks.GroupBy(p => p).Min(g => g.Count()), Is.GreaterThan(300 / connections / 2), "reasonably even spread");
        });
    }

    [Test]
    public void Select_NonPositiveConnections_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PartitionRouter.Select("k", 0));
    }
}
