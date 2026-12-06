using MedIO.Mllp.Parsing;
using NHapi.Base.Parser;

namespace MedIO.Mllp.Parsers.NHapi;

/// <summary>
/// An <see cref="IHl7Parser"/> that reads the MSH fields the library needs with the built-in parser (cheap, and the same on every feed)
/// and gives the handler a full NHapi model: <see cref="MedIO.Mllp.Server.MllpMessage.Parsed"/> is an <c>NHapi.Base.Model.IMessage</c>, typically a
/// version-specific message such as <c>NHapi.Model.V251.Message.ADT_A01</c>. Models for HL7 2.3, 2.3.1, 2.4, 2.5, 2.5.1, 2.6, 2.7.1 and 2.8.1 are included.
/// </summary>
public sealed class NHapiParser : IHl7Parser
{
    private readonly MshOnlyParser _header = new();

    /// <inheritdoc />
    public Hl7Header ParseHeader(ReadOnlySpan<char> message) => _header.ParseHeader(message);

    /// <summary>Parses the message into an NHapi <c>IMessage</c>.</summary>
    /// <exception cref="Hl7ParseException">NHapi could not parse it. The exception carries no detail from NHapi, because its messages can quote the HL7 content (PHI).</exception>
    public object? Parse(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        try
        {
            return new PipeParser().Parse(message); // a parser per call: NHapi parsers are not documented as thread-safe
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new Hl7ParseException("NHapi could not parse the message.");
        }
    }
}
