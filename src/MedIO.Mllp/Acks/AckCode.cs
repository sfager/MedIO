namespace MedIO.Mllp.Acks;

/// <summary>Acknowledgement code (MSA-1).</summary>
/// <remarks>
/// The library builds <see cref="AA"/>, <see cref="AE"/> and <see cref="AR"/> (original mode).
/// The commit codes are read from partners' ACKs and are built once enhanced mode exists.
/// </remarks>
public enum AckCode
{
    /// <summary>Application accept.</summary>
    AA,

    /// <summary>Application error: the message was understood but could not be processed. Senders do not auto-retry.</summary>
    AE,

    /// <summary>Application reject: the message was refused. Senders may retry.</summary>
    AR,

    /// <summary>Commit accept (enhanced mode).</summary>
    CA,

    /// <summary>Commit error (enhanced mode). Senders do not auto-retry.</summary>
    CE,

    /// <summary>Commit reject (enhanced mode). Senders may retry.</summary>
    CR,
}
