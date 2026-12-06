using MedIO.Mllp.Configuration;
using MedIO.Mllp.Parsing;

namespace MedIO.Mllp.Acks;

/// <summary>When an acknowledgement is wanted: the values of MSH-15 and MSH-16.</summary>
internal enum AckCondition
{
    /// <summary>AL: always.</summary>
    Always,

    /// <summary>NE: never.</summary>
    Never,

    /// <summary>SU: only on success.</summary>
    Success,

    /// <summary>ER: only on error or rejection.</summary>
    Error,
}

/// <summary>
/// Which acknowledgements a received message gets, from the feed's settings and the message's MSH-15 and MSH-16.
/// Original mode (the default) sends one ACK. Enhanced mode, on a feed that opts in and a message that asks for it,
/// sends a commit ACK (<c>CA</c>/<c>CE</c>/<c>CR</c>) per MSH-15 and an application ACK (<c>AA</c>/<c>AE</c>/<c>AR</c>) per MSH-16.
/// </summary>
internal readonly record struct AckPlan(bool Release2, bool Enhanced, AckCondition Commit, AckCondition Application)
{
    /// <summary>Works out the plan. A message with both MSH-15 and MSH-16 blank always gets an original-mode ACK; a blank one of the two means never.</summary>
    public static AckPlan For(MllpFeedSettings feed, Hl7Header header)
    {
        ArgumentNullException.ThrowIfNull(feed);
        ArgumentNullException.ThrowIfNull(header);
        var asked = header.AcceptAcknowledgmentType.Length > 0 || header.ApplicationAcknowledgmentType.Length > 0;
        if (feed.AckMode != MllpAckMode.Enhanced || !asked)
        {
            return new AckPlan(feed.MllpRelease2, false, AckCondition.Always, AckCondition.Always);
        }

        return new AckPlan(feed.MllpRelease2, true, Parse(header.AcceptAcknowledgmentType), Parse(header.ApplicationAcknowledgmentType));
    }

    /// <summary>Whether the commit ACK with <paramref name="code"/> should be sent.</summary>
    public bool WantsCommit(AckCode code) => Allows(Commit, code is AckCode.CA);

    /// <summary>Whether the application ACK with <paramref name="code"/> should be sent.</summary>
    public bool WantsApplication(AckCode code) => Allows(Application, code is AckCode.AA);

    private static bool Allows(AckCondition condition, bool success) => condition switch
    {
        AckCondition.Never => false,
        AckCondition.Success => success,
        AckCondition.Error => !success,
        _ => true,
    };

    private static AckCondition Parse(string value) => value switch
    {
        "" or "NE" => AckCondition.Never,
        "SU" => AckCondition.Success,
        "ER" => AckCondition.Error,
        _ => AckCondition.Always, // AL, and anything unrecognised: an acknowledgement the sender did not need is harmless
    };
}
