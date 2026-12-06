using Microsoft.Extensions.DependencyInjection;

namespace MedIO.Mllp.Storage;

/// <summary>A store registered under a name that feeds select with <c>Store</c>.</summary>
internal sealed record MllpStoreRegistration(string Name, Type StoreType);

/// <summary>Resolves a feed's <c>Store</c> name to an <see cref="IMllpMessageStore"/>. <c>None</c> means the handler owns durability.</summary>
internal sealed class MllpStoreRegistry
{
    public const string None = "None";

    private readonly IServiceProvider _services;
    private readonly Dictionary<string, Type> _types = new(StringComparer.OrdinalIgnoreCase);

    public MllpStoreRegistry(IServiceProvider services, IEnumerable<MllpStoreRegistration> registrations)
    {
        _services = services;
        foreach (var registration in registrations)
        {
            _types[registration.Name] = registration.StoreType;
        }
    }

    public static bool IsNone(string name) => string.Equals(name, None, StringComparison.OrdinalIgnoreCase);

    /// <exception cref="InvalidOperationException">No store has this name.</exception>
    public IMllpMessageStore Get(string name) =>
        _types.TryGetValue(name, out var type)
            ? (IMllpMessageStore)_services.GetRequiredService(type)
            : throw new InvalidOperationException($"No IMllpMessageStore is registered under the name '{name}'. Register it with AddMllpMessageStore<T>(\"{name}\") or its package's Add method.");
}
