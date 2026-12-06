using MedIO.Mllp.Configuration;
using MedIO.Mllp.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MedIO.Mllp.Tests.Diagnostics;

[TestFixture]
public class MllpDebugGateTests
{
    private sealed class ManualTime(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private static MllpDebugGate Gate(bool enabled, TimeSpan duration, TimeProvider time)
    {
        var options = new MllpOptions();
        options.RedactedDebug.Enabled = enabled;
        options.RedactedDebug.Duration = duration;
        return new MllpDebugGate(Options.Create(options), NullLogger<MllpDebugGate>.Instance, time);
    }

    [Test]
    public void IsActive_DefaultOptions_IsOff()
    {
        var gate = new MllpDebugGate(Options.Create(new MllpOptions()), NullLogger<MllpDebugGate>.Instance);

        Assert.That(gate.IsActive, Is.False);
    }

    [Test]
    public void IsActive_EnabledWithinDuration_IsOn()
    {
        var time = new ManualTime(DateTimeOffset.UtcNow);
        var gate = Gate(true, TimeSpan.FromMinutes(15), time);
        time.Advance(TimeSpan.FromMinutes(14));

        Assert.That(gate.IsActive, Is.True);
    }

    [Test]
    public void IsActive_DurationElapsed_SwitchesItselfOff()
    {
        var time = new ManualTime(DateTimeOffset.UtcNow);
        var gate = Gate(true, TimeSpan.FromMinutes(15), time);
        time.Advance(TimeSpan.FromMinutes(15));

        Assert.That(gate.IsActive, Is.False);
    }

    [Test]
    public void IsActive_NotEnabledEvenWithADuration_IsOff()
    {
        var gate = Gate(false, TimeSpan.FromHours(1), TimeProvider.System);

        Assert.That(gate.IsActive, Is.False);
    }
}
