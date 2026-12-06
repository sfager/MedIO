namespace MedIO.Mllp.Framing;

/// <summary>The byte stream violated MLLP framing in a way that cannot be resynchronized.</summary>
/// <remarks>Messages never include frame content, because HL7 payloads contain PHI.</remarks>
public class MllpFramingException : Exception
{
    /// <summary>Creates the exception with a message that must not contain payload bytes.</summary>
    public MllpFramingException(string message)
        : base(message)
    {
    }
}

/// <summary>A frame's payload exceeded the configured maximum message size.</summary>
public sealed class MllpFrameTooLargeException : MllpFramingException
{
    /// <summary>Creates the exception for the given limit.</summary>
    public MllpFrameTooLargeException(int maxMessageBytes)
        : base($"MLLP frame exceeds the maximum message size of {maxMessageBytes} bytes.")
    {
        MaxMessageBytes = maxMessageBytes;
    }

    /// <summary>The limit that was exceeded.</summary>
    public int MaxMessageBytes { get; }
}
