using MedIO.Mllp.Acks;
using MedIO.Mllp.Configuration;
using MedIO.Mllp.Dedupe.Redis;
using MedIO.Mllp.IntegrationTests.Support;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.Redis;

namespace MedIO.Mllp.IntegrationTests.Stores;

/// <summary>
/// Runs three server replicas against a real Redis in a Docker container (Testcontainers). Skipped when Docker is not running.
/// </summary>
[TestFixture]
public class RedisDedupeCacheTests
{
    private RedisContainer? _redis;

    [OneTimeSetUp]
    public async Task StartRedis()
    {
        try
        {
            _redis = new RedisBuilder("redis:7-alpine").Build();
            await _redis.StartAsync();
        }
        catch (Exception ex)
        {
            _redis = null;
            Assert.Ignore($"Docker is not available, so the Redis dedupe tests are skipped ({ex.GetType().Name}). Start Docker Desktop to run them.");
        }
    }

    [OneTimeTearDown]
    public async Task StopRedis()
    {
        if (_redis is not null)
        {
            await _redis.DisposeAsync();
        }
    }

    private Task<ServerHarness> Replica(string instance, Action<MllpOptions>? root = null) =>
        ServerHarness.StartAsync(
            ServerHarness.PlainResults(root: root),
            extend: (_, builder) => builder.AddMllpRedisDedupeCache(o =>
            {
                o.Configuration = _redis!.GetConnectionString() + ",abortConnect=false,connectTimeout=1000,syncTimeout=1000";
                o.InstanceName = instance + ":";
            }));

    private static async Task<AckCode?> Send(ServerHarness server, string controlId)
    {
        await using var client = await RawMllpClient.ConnectAsync(server.PortOf());
        await client.SendAsync(Hl7Samples.Message(controlId: controlId));
        return (await client.ReadAckAsync())?.Code;
    }

    [Test]
    public async Task ThreeReplicas_RetryOnAnotherReplica_IsHandledOnceAndGetsTheOriginalCode()
    {
        var instance = Guid.NewGuid().ToString("N");
        await using var a = await Replica(instance);
        await using var b = await Replica(instance);
        await using var c = await Replica(instance);

        var codes = new[] { await Send(a, "REDIS-1"), await Send(b, "REDIS-1"), await Send(c, "REDIS-1"), await Send(a, "REDIS-1") };

        Assert.Multiple(() =>
        {
            Assert.That(codes, Has.All.EqualTo(AckCode.AA));
            Assert.That(a.Handler.Received.Count + b.Handler.Received.Count + c.Handler.Received.Count, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task EntriesExpireAfterTheDedupeWindow()
    {
        var instance = Guid.NewGuid().ToString("N");
        await using var a = await Replica(instance, o => o.DedupeWindow = TimeSpan.FromSeconds(1));
        await using var b = await Replica(instance, o => o.DedupeWindow = TimeSpan.FromSeconds(1));

        await Send(a, "REDIS-2");
        await Task.Delay(TimeSpan.FromSeconds(2.5));
        await Send(b, "REDIS-2");

        Assert.That(a.Handler.Received.Count + b.Handler.Received.Count, Is.EqualTo(2));
    }

    [Test]
    public async Task ReplicasWithDifferentInstanceNames_DoNotShareEntries()
    {
        await using var a = await Replica(Guid.NewGuid().ToString("N"));
        await using var b = await Replica(Guid.NewGuid().ToString("N"));

        await Send(a, "REDIS-3");
        await Send(b, "REDIS-3");

        Assert.That(a.Handler.Received.Count + b.Handler.Received.Count, Is.EqualTo(2));
    }

    [Test]
    public async Task RedisGoesDown_MessagesAreStillHandledAndTheFailureIsLogged()
    {
        await using var redis = new RedisBuilder("redis:7-alpine").Build();
        await redis.StartAsync();
        await using var server = await ServerHarness.StartAsync(
            ServerHarness.PlainResults(),
            extend: (_, builder) => builder.AddMllpRedisDedupeCache(o =>
            {
                o.Configuration = redis.GetConnectionString() + ",abortConnect=false,connectTimeout=500,syncTimeout=500";
                o.InstanceName = "down:";
            }));
        Assert.That(await Send(server, "REDIS-4"), Is.EqualTo(AckCode.AA));

        await redis.StopAsync();
        var during = await Send(server, "REDIS-5");

        Assert.Multiple(() =>
        {
            Assert.That(during, Is.EqualTo(AckCode.AA));
            Assert.That(server.Handler.Received.Select(m => m.Header.ControlId), Does.Contain("REDIS-5"));
            Assert.That(server.Logs.Lines, Has.Some.Contains("dedupe cache failed"));
        });
    }
}
