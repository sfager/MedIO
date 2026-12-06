using Azure.Identity;
using Azure.Security.KeyVault.Certificates;
using MedIO.Mllp.Configuration;
using MedIO.Mllp.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace MedIO.Mllp.KeyVault;

/// <summary>Registers the Key Vault certificate provider.</summary>
public static class MllpKeyVaultBuilderExtensions
{
    /// <summary>
    /// Serves the certificates named by feeds' <c>CertificateRef</c> from Azure Key Vault, using managed identity, and refreshes them
    /// every <c>CertificateRefreshInterval</c> so a rotated certificate reaches new connections without a restart.
    /// Replaces any other <see cref="IMllpCertificateProvider"/>. The host fails to start if a certificate cannot be loaded.
    /// </summary>
    public static IMllpBuilder AddMllpKeyVaultCertificates(this IMllpBuilder builder, Action<MllpKeyVaultOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new MllpKeyVaultOptions();
        configure(options);
        if (options.VaultUri is null)
        {
            throw new ArgumentException("MllpKeyVaultOptions.VaultUri is required.", nameof(configure));
        }

        var services = builder.Services;
        services.AddSingleton<IKeyVaultCertificateSource>(_ =>
        {
            var credential = options.Credential
                ?? new DefaultAzureCredential(new DefaultAzureCredentialOptions { ManagedIdentityClientId = options.ManagedIdentityClientId });
            return new AzureKeyVaultCertificateSource(new CertificateClient(options.VaultUri, credential));
        });
        AddProvider(services);
        return builder;
    }

    /// <summary>Registers the provider on a source the host supplies; used by tests.</summary>
    internal static IMllpBuilder AddMllpKeyVaultCertificates(this IMllpBuilder builder, IKeyVaultCertificateSource source)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddSingleton(source);
        AddProvider(builder.Services);
        return builder;
    }

    private static void AddProvider(IServiceCollection services)
    {
        services.RemoveAll<IMllpCertificateProvider>();
        services.AddSingleton<KeyVaultCertificateProvider>();
        services.AddSingleton<IMllpCertificateProvider>(sp => sp.GetRequiredService<KeyVaultCertificateProvider>());
        services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<KeyVaultCertificateProvider>());
    }
}
