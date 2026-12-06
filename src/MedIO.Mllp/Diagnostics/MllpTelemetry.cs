using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace MedIO.Mllp.Diagnostics;

/// <summary>
/// The <c>MedIO.Mllp</c> meter and activity source. Hosts subscribe to <see cref="Name"/> in OpenTelemetry.
/// Instruments are added by the phase that needs them (see <c>docs/design.md</c>, Metrics).
/// </summary>
/// <remarks>Instruments and tags must never carry message bodies or other PHI.</remarks>
public static class MllpTelemetry
{
    /// <summary>The name of both the meter and the activity source.</summary>
    public const string Name = "MedIO.Mllp";

    /// <summary>The meter for all <c>mllp.*</c> instruments.</summary>
    internal static readonly Meter Meter = new(Name);

    /// <summary>The source for one span per message, linked across services by MSH-10.</summary>
    internal static readonly ActivitySource ActivitySource = new(Name);
}
