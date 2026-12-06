using MedIO.Mllp.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MedIO.Mllp.Stores.Sql;

/// <summary>Registers the SQL message store.</summary>
public static class MllpSqlStoreBuilderExtensions
{
    /// <summary>The name feeds use to select this store: <c>Store: "Sql"</c>.</summary>
    public const string StoreName = "Sql";

    /// <summary>
    /// Adds the SQL store under the name <c>Sql</c>, with its hourly purge job. Feeds that set <c>Store: "Sql"</c> are saved
    /// before they are acknowledged.
    /// </summary>
    public static IMllpBuilder AddMllpSqlStore(this IMllpBuilder builder, Action<MllpSqlStoreOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);
        var options = new MllpSqlStoreOptions();
        configure(options);

        var services = builder.Services;
        services.AddSingleton(options);
        services.AddSingleton(sp => new SqlMessageStore(sp.GetRequiredService<MllpSqlStoreOptions>(), sp.GetRequiredService<ILogger<SqlMessageStore>>()));
        services.AddSingleton<IHostedService>(sp => new SqlPurgeService(
            sp.GetRequiredService<SqlMessageStore>(),
            sp.GetRequiredService<MllpSqlStoreOptions>(),
            sp.GetRequiredService<ILogger<SqlPurgeService>>()));
        return builder.AddMllpMessageStore<SqlMessageStore>(StoreName);
    }
}
