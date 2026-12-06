namespace MedIO.Mllp.Acks;

/// <summary>Original-mode acknowledgement code (MSA-1).</summary>
public enum AckCode
{
    /// <summary>Application accept.</summary>
    AA,

    /// <summary>Application error: the message was understood but could not be processed. Senders do not auto-retry.</summary>
    AE,

    /// <summary>Application reject: the message was refused. Senders may retry.</summary>
    AR,
}
