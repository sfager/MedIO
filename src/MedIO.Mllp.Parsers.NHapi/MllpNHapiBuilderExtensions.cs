using MedIO.Mllp.Configuration;

namespace MedIO.Mllp.Parsers.NHapi;

/// <summary>Registers the NHapi parser.</summary>
public static class MllpNHapiBuilderExtensions
{
    /// <summary>The name feeds use to select this parser: <c>Parser: "NHapi"</c>.</summary>
    public const string ParserName = "NHapi";

    /// <summary>Registers <see cref="NHapiParser"/> under the name <c>NHapi</c>.</summary>
    public static IMllpBuilder AddMllpNHapiParser(this IMllpBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddHl7Parser<NHapiParser>(ParserName);
    }
}
