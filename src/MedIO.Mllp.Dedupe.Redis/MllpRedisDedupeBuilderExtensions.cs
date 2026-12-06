using MedIO.Mllp.Configuration;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.DependencyInjection;

namespace MedIO.Mllp.Dedupe.Redis;

/// <summary>Registers the Redis-backed dedupe cache.</summary>
public static class MllpRedisDedupeBuilderExtensions
{
    /// <summary>
    /// Shares the dedupe cache between replicas through Azure Cache for Redis, replacing the per-process default. Use it whenever more
    /// than one replica runs, so a client that retries on another replica still gets the original ACK instead of being handled twice.
    /// If Redis is unreachable the server keeps handling messages without deduping them (and logs it) rather than refusing them.
    /// </summary>
    /// <param name="builder">The MLLP builder.</param>
    /// <param name="configure">Sets the Redis connection (<c>Configuration</c>) and instance name. The connection string comes from Key Vault or user secrets.</param>
    public static IMllpBuilder AddMllpRedisDedupeCache(this IMllpBuilder builder, Action<RedisCacheOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);
        builder.Services.AddStackExchangeRedisCache(configure);
        return builder.AddMllpDistributedDedupeCache();
    }
}
