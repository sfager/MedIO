using MedIO.Mllp.Diagnostics;
using MedIO.Mllp.Client;
using MedIO.Mllp.Parsing;
using MedIO.Mllp.Security;
using MedIO.Mllp.Server;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MedIO.Mllp.Configuration;

/// <summary>Registers the server and the pluggable parts on an <see cref="IMllpBuilder"/>.</summary>
public static class MllpBuilderExtensions
{
    /// <summary>
    /// Runs the MLLP server as a hosted service. Register an <see cref="IMllpMessageHandler"/> too (or use
    /// <see cref="AddMllpServer{THandler}"/>), and an <see cref="IMllpCertificateProvider"/> for feeds that use TLS.
    /// </summary>
    public static IMllpBuilder AddMllpServer(this IMllpBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        AddSharedServices(services);
        if (services.Any(d => d.ServiceType == typeof(MllpServer)))
        {
            return builder;
        }

        services.AddSingleton(sp => new MllpServer(
            sp.GetRequiredService<IMllpFeedCatalog>(),
            sp.GetRequiredService<IOptions<MllpOptions>>(),
            sp.GetRequiredService<IMllpMessageHandler>(),
            sp.GetRequiredService<MllpParserRegistry>(),
            sp.GetRequiredService<IMllpCertificateValidator>(),
            sp.GetService<IMllpCertificateProvider>(),
            sp.GetRequiredService<ILogger<MllpServer>>(),
            sp.GetRequiredService<MllpDebugGate>()));
        services.AddSingleton<Microsoft.Extensions.Hosting.IHostedService>(sp => sp.GetRequiredService<MllpServer>());
        return builder;
    }

    /// <summary>Registers <see cref="IMllpClientFactory"/>, which hands out a client per partner feed.</summary>
    public static IMllpBuilder AddMllpClient(this IMllpBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        AddSharedServices(services);
        services.TryAddSingleton<IMllpClientFactory>(sp => new MllpClientFactory(
            sp.GetRequiredService<IMllpFeedCatalog>(),
            sp.GetRequiredService<IOptions<MllpOptions>>(),
            sp.GetRequiredService<MllpParserRegistry>(),
            sp.GetRequiredService<IMllpCertificateValidator>(),
            sp.GetService<IMllpCertificateProvider>(),
            sp.GetRequiredService<ILogger<MllpClient>>(),
            sp.GetRequiredService<MllpDebugGate>()));
        return builder;
    }

    /// <summary>Runs the MLLP server with <typeparamref name="THandler"/> as the message handler.</summary>
    public static IMllpBuilder AddMllpServer<THandler>(this IMllpBuilder builder)
        where THandler : class, IMllpMessageHandler
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton<IMllpMessageHandler, THandler>();
        return builder.AddMllpServer();
    }

    /// <summary>Registers a parser that feeds select by name with <c>Parser</c>.</summary>
    public static IMllpBuilder AddHl7Parser<TParser>(this IMllpBuilder builder, string name)
        where TParser : class, IHl7Parser
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        builder.Services.TryAddSingleton<TParser>();
        builder.Services.AddSingleton(new MllpParserRegistration(name, typeof(TParser)));
        return builder;
    }

    internal static void AddSharedServices(IServiceCollection services)
    {
        services.TryAddSingleton<IMllpCertificateValidator, DefaultMllpCertificateValidator>();
        services.TryAddSingleton<MllpParserRegistry>();
        services.TryAddSingleton<MllpDebugGate>();
    }
}
