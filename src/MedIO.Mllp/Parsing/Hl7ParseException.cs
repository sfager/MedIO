namespace MedIO.Mllp.Parsing;

/// <summary>A message could not be read as HL7 v2. Messages never include message content, because it is PHI.</summary>
public sealed class Hl7ParseException : Exception
{
    /// <summary>Creates the exception with a message that must not contain message content.</summary>
    public Hl7ParseException(string message)
        : base(message)
    {
    }
}
