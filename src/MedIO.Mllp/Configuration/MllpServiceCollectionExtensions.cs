using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MedIO.Mllp.Parsing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace MedIO.Mllp.Configuration;

/// <summary>Returned by <c>AddMllp</c> so later registrations (presets, parsers, stores) chain off it.</summary>
public interface IMllpBuilder
{
    /// <summary>The service collection being configured.</summary>
    IServiceCollection Services { get; }
}

/// <summary>Registers MedIO.Mllp options, validation and the feed catalog.</summary>
public static class MllpServiceCollectionExtensions
{
    /// <summary>Registers MLLP options with startup validation, optionally configured in code.</summary>
    public static IMllpBuilder AddMllp(this IServiceCollection services, Action<MllpOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var builder = AddCore(services);
        if (configure is not null)
        {
            services.Configure(configure);
        }

        return builder;
    }

    /// <summary>Registers MLLP options bound from the <c>MedIO:Mllp</c> section of <paramref name="configuration"/>, validated at startup.</summary>
    public static IMllpBuilder AddMllp(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        var builder = AddCore(services);
        services.AddOptions<MllpOptions>().Bind(configuration.GetSection(MllpOptions.SectionName));
        return builder;
    }

    /// <summary>Adds a customer-defined feed preset that feeds can name in <c>Preset</c>.</summary>
    public static IMllpBuilder AddMllpFeedPreset(this IMllpBuilder builder, string name, Action<MllpPresetOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(configure);
        builder.Services.Configure<MllpOptions>(options =>
        {
            var preset = new MllpPresetOptions();
            configure(preset);
            options.Presets[name] = preset;
        });
        return builder;
    }

    private static MllpBuilder AddCore(IServiceCollection services)
    {
        services.AddOptions<MllpOptions>().ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<MllpOptions>, MllpOptionsValidator>());
        services.TryAddSingleton<IMllpFeedCatalog, MllpFeedCatalog>();
        services.TryAddSingleton<MshOnlyParser>();
        services.AddSingleton(new MllpParserRegistration("MshOnly", typeof(MshOnlyParser)));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, MllpFeedSettingsLogger>());
        return new MllpBuilder(services);
    }

    private sealed class MllpBuilder(IServiceCollection services) : IMllpBuilder
    {
        public IServiceCollection Services { get; } = services;
    }
}
