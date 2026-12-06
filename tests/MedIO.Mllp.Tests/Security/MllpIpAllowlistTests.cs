using System.Net;
using MedIO.Mllp.Security;

namespace MedIO.Mllp.Tests.Security;

[TestFixture]
public class MllpIpAllowlistTests
{
    private static MllpIpAllowlist Create(params string[] entries)
    {
        Assert.That(MllpIpAllowlist.TryCreate(entries, out var list, out _), Is.True);
        return list!;
    }

    [TestCase("10.1.2.3", true)]
    [TestCase("10.1.255.255", true)]
    [TestCase("10.2.0.1", false)]
    [TestCase("192.168.0.1", false)]
    public void Allows_CidrRange_MatchesAddressesInsideOnly(string address, bool expected)
    {
        var list = Create("10.1.0.0/16");

        Assert.That(list.Allows(IPAddress.Parse(address)), Is.EqualTo(expected));
    }

    [Test]
    public void Allows_SingleAddress_MatchesOnlyThatAddress()
    {
        var list = Create("203.0.113.7");

        Assert.Multiple(() =>
        {
            Assert.That(list.Allows(IPAddress.Parse("203.0.113.7")), Is.True);
            Assert.That(list.Allows(IPAddress.Parse("203.0.113.8")), Is.False);
        });
    }

    [Test]
    public void Allows_SeveralEntries_AcceptsAnyOfThem()
    {
        var list = Create("10.0.0.0/8", "2001:db8::/32");

        Assert.Multiple(() =>
        {
            Assert.That(list.Allows(IPAddress.Parse("10.9.9.9")), Is.True);
            Assert.That(list.Allows(IPAddress.Parse("2001:db8::1")), Is.True);
            Assert.That(list.Allows(IPAddress.Parse("2001:db9::1")), Is.False);
        });
    }

    [Test]
    public void Allows_IPv4MappedIPv6Address_IsJudgedAsIPv4()
    {
        var list = Create("10.1.0.0/16");

        Assert.That(list.Allows(IPAddress.Parse("::ffff:10.1.2.3")), Is.True);
    }

    [Test]
    public void TryCreate_EmptyList_MeansAnyAddress()
    {
        var ok = MllpIpAllowlist.TryCreate([], out var list, out var bad);

        Assert.Multiple(() =>
        {
            Assert.That(ok, Is.True);
            Assert.That(list, Is.Null);
            Assert.That(bad, Is.Null);
        });
    }

    [TestCase("not-an-ip")]
    [TestCase("10.0.0.0/33")]
    [TestCase("")]
    [TestCase("10.0.0.0/")]
    public void TryCreate_BadEntry_FailsAndNamesIt(string entry)
    {
        var ok = MllpIpAllowlist.TryCreate(["10.0.0.0/8", entry], out var list, out var bad);

        Assert.Multiple(() =>
        {
            Assert.That(ok, Is.False);
            Assert.That(list, Is.Null);
            Assert.That(bad, Is.EqualTo(entry));
        });
    }
}
