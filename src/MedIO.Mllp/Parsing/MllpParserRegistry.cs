using Microsoft.Extensions.DependencyInjection;

namespace MedIO.Mllp.Parsing;

/// <summary>A parser registered under a name that feeds select with <c>Parser</c>.</summary>
internal sealed record MllpParserRegistration(string Name, Type ParserType);

/// <summary>Resolves a feed's <c>Parser</c> name to an <see cref="IHl7Parser"/>.</summary>
internal sealed class MllpParserRegistry
{
    private readonly IServiceProvider _services;
    private readonly Dictionary<string, Type> _types = new(StringComparer.OrdinalIgnoreCase);

    public MllpParserRegistry(IServiceProvider services, IEnumerable<MllpParserRegistration> registrations)
    {
        _services = services;
        foreach (var registration in registrations)
        {
            _types[registration.Name] = registration.ParserType;
        }
    }

    public bool IsRegistered(string name) => _types.ContainsKey(name);

    /// <exception cref="InvalidOperationException">No parser has this name.</exception>
    public IHl7Parser Get(string name) =>
        _types.TryGetValue(name, out var type)
            ? (IHl7Parser)_services.GetRequiredService(type)
            : throw new InvalidOperationException($"No IHl7Parser is registered under the name '{name}'.");
}
