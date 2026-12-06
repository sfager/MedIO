using MedIO.Mllp.Client;

namespace MedIO.Mllp.Tests.Client;

[TestFixture]
public class RetryBackoffTests
{
    private static readonly TimeSpan s_base = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan s_max = TimeSpan.FromSeconds(10);

    [Test]
    public void Compute_FirstRetry_IsBetweenHalfAndFullBaseDelay()
    {
        var low = RetryBackoff.Compute(1, s_base, s_max, 0.0);
        var high = RetryBackoff.Compute(1, s_base, s_max, 0.999999);

        Assert.Multiple(() =>
        {
            Assert.That(low, Is.EqualTo(TimeSpan.FromMilliseconds(100)));
            Assert.That(high, Is.GreaterThan(TimeSpan.FromMilliseconds(199)).And.LessThanOrEqualTo(s_base));
        });
    }

    [Test]
    public void Compute_EachRetry_DoublesTheCeiling()
    {
        var ceilings = Enumerable.Range(1, 5).Select(n => RetryBackoff.Compute(n, s_base, s_max, 1.0)).ToArray();

        Assert.That(ceilings, Is.EqualTo(new[] { 200, 400, 800, 1600, 3200 }.Select(ms => TimeSpan.FromMilliseconds(ms))));
    }

    [Test]
    public void Compute_ManyRetries_CapsAtMaxDelayWithoutOverflow()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RetryBackoff.Compute(30, s_base, s_max, 1.0), Is.EqualTo(s_max));
            Assert.That(RetryBackoff.Compute(10_000, s_base, s_max, 1.0), Is.EqualTo(s_max));
        });
    }

    [Test]
    public void Compute_Jitter_SpreadsDelaysWithinTheWindow()
    {
        var delays = Enumerable.Range(0, 100).Select(i => RetryBackoff.Compute(3, s_base, s_max, i / 100.0)).ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(delays, Has.All.InRange(TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(800)));
            Assert.That(delays.Distinct().Count(), Is.GreaterThan(50));
        });
    }

    [Test]
    public void Compute_RetryNumberBelowOne_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => RetryBackoff.Compute(0, s_base, s_max, 0.5));
    }
}
