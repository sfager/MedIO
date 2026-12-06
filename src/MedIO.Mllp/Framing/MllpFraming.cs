namespace MedIO.Mllp.Framing;

/// <summary>Constants of the MLLP wire format: <c>VT payload FS CR</c>.</summary>
internal static class MllpFraming
{
    /// <summary>Start block (VT) that begins a frame.</summary>
    public const byte StartBlock = 0x0B;

    /// <summary>End block (FS) that ends the payload.</summary>
    public const byte EndBlock = 0x1C;

    /// <summary>Carriage return that must follow the end block immediately.</summary>
    public const byte CarriageReturn = 0x0D;

    /// <summary>MLLP Release 2 commit acknowledgement: the payload of a frame that says the message was accepted at transport level (ACK, 0x06).</summary>
    public const byte CommitAck = 0x06;

    /// <summary>MLLP Release 2 commit negative acknowledgement: the payload of a frame that says the message was not accepted at transport level (NAK, 0x15).</summary>
    public const byte CommitNak = 0x15;

    /// <summary>Default cap on a frame's payload: 1 MiB.</summary>
    public const int DefaultMaxMessageBytes = 1024 * 1024;
}
