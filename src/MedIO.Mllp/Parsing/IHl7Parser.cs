namespace MedIO.Mllp.Parsing;

/// <summary>
/// Reads HL7 v2 messages for the library. The core package ships <see cref="MshOnlyParser"/>;
/// other parsers (for example NHapi) are separate packages, and hosts can register their own.
/// </summary>
public interface IHl7Parser
{
    /// <summary>Reads the MSH fields (and partition keys) the library needs.</summary>
    /// <param name="message">The decoded message, segments separated by carriage returns.</param>
    /// <exception cref="Hl7ParseException">The message does not start with an MSH segment.</exception>
    Hl7Header ParseHeader(ReadOnlySpan<char> message);

    /// <summary>Builds a full model of the message for the handler, or returns <see langword="null"/> when the parser has none.</summary>
    object? Parse(string message);
}
