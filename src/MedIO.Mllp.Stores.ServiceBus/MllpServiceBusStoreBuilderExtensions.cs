using MedIO.Mllp.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MedIO.Mllp.Stores.ServiceBus;

/// <summary>Registers the Azure Service Bus message store.</summary>
public static class MllpServiceBusStoreBuilderExtensions
{
    /// <summary>The name feeds use to select this store: <c>Store: "ServiceBus"</c>.</summary>
    public const string StoreName = "ServiceBus";

    /// <summary>
    /// Adds the Service Bus store under the name <c>ServiceBus</c>, with its dead-letter purge job. Feeds that set
    /// <c>Store: "ServiceBus"</c> are sent to the queue before they are acknowledged.
    /// </summary>
    public static IMllpBuilder AddMllpServiceBusStore(this IMllpBuilder builder, Action<MllpServiceBusStoreOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new MllpServiceBusStoreOptions();
        configure(options);
        Validate(options);
        return builder.Register(options, _ => new AzureServiceBusTransport(options));
    }

    /// <summary>Registers the store on a transport the caller supplies; used by tests.</summary>
    internal static IMllpBuilder AddMllpServiceBusStore(this IMllpBuilder builder, MllpServiceBusStoreOptions options, IServiceBusTransport transport)
    {
        ArgumentNullException.ThrowIfNull(builder);
        Validate(options);
        return builder.Register(options, _ => transport);
    }

    private static IMllpBuilder Register(this IMllpBuilder builder, MllpServiceBusStoreOptions options, Func<IServiceProvider, IServiceBusTransport> transport)
    {
        var services = builder.Services;
        services.AddSingleton(options);
        services.AddSingleton(transport);
        services.AddSingleton(sp => new ServiceBusMessageStore(sp.GetRequiredService<IServiceBusTransport>(), options));
        services.AddSingleton<IHostedService>(sp => new ServiceBusMaintenanceService(
            sp.GetRequiredService<IServiceBusTransport>(),
            options,
            sp.GetRequiredService<ILogger<ServiceBusMaintenanceService>>()));
        return builder.AddMllpMessageStore<ServiceBusMessageStore>(StoreName);
    }

    private static void Validate(MllpServiceBusStoreOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.ConnectionString) && string.IsNullOrWhiteSpace(options.FullyQualifiedNamespace))
        {
            throw new ArgumentException("Set FullyQualifiedNamespace (managed identity) or ConnectionString.", nameof(options));
        }

        if (string.IsNullOrWhiteSpace(options.QueueName) || options.Retention <= TimeSpan.Zero || options.PurgeInterval <= TimeSpan.Zero || options.DuplicateDetectionWindow <= TimeSpan.Zero)
        {
            throw new ArgumentException("QueueName must be set, and Retention, PurgeInterval and DuplicateDetectionWindow must be positive.", nameof(options));
        }
    }
}
