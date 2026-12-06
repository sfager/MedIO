using MedIO.Mllp.Acks;
using MedIO.Mllp.Storage;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace MedIO.Mllp.Tests.Storage;

[TestFixture]
public class DedupeCacheTests
{
    private sealed class ManualTime(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private static readonly TimeSpan s_window = TimeSpan.FromMinutes(10);

    [Test]
    public async Task InMemory_UnseenKey_ReturnsNull()
    {
        var cache = new InMemoryDedupeCache();

        Assert.That(await cache.TryGetAsync("k", CancellationToken.None), Is.Null);
    }

    [TestCase(AckCode.AA)]
    [TestCase(AckCode.AE)]
    public async Task InMemory_SeenKey_ReturnsTheOriginalCode(AckCode code)
    {
        var cache = new InMemoryDedupeCache();
        await cache.SetAsync("k", code, s_window, CancellationToken.None);

        Assert.That(await cache.TryGetAsync("k", CancellationToken.None), Is.EqualTo(code));
    }

    [Test]
    public async Task InMemory_AfterTheWindow_ForgetsTheKey()
    {
        var time = new ManualTime(DateTimeOffset.UtcNow);
        var cache = new InMemoryDedupeCache(time);
        await cache.SetAsync("k", AckCode.AA, s_window, CancellationToken.None);

        time.Advance(s_window - TimeSpan.FromSeconds(1));
        var inside = await cache.TryGetAsync("k", CancellationToken.None);
        time.Advance(TimeSpan.FromSeconds(2));
        var outside = await cache.TryGetAsync("k", CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(inside, Is.EqualTo(AckCode.AA));
            Assert.That(outside, Is.Null);
        });
    }

    [Test]
    public async Task InMemory_ManyExpiredEntries_AreSweptSoMemoryDoesNotGrowForever()
    {
        var time = new ManualTime(DateTimeOffset.UtcNow);
        var cache = new InMemoryDedupeCache(time);
        for (var i = 0; i < 2000; i++)
        {
            await cache.SetAsync($"old-{i}", AckCode.AA, s_window, CancellationToken.None);
        }

        time.Advance(s_window + TimeSpan.FromMinutes(1));
        for (var i = 0; i < 1024; i++)
        {
            await cache.SetAsync($"new-{i}", AckCode.AA, s_window, CancellationToken.None);
        }

        Assert.That(cache.Count, Is.LessThan(1100));
    }

    [Test]
    public async Task InMemory_SettingTheSameKeyAgain_ReplacesTheCode()
    {
        var cache = new InMemoryDedupeCache();
        await cache.SetAsync("k", AckCode.AE, s_window, CancellationToken.None);
        await cache.SetAsync("k", AckCode.AA, s_window, CancellationToken.None);

        Assert.That(await cache.TryGetAsync("k", CancellationToken.None), Is.EqualTo(AckCode.AA));
    }

    [Test]
    public async Task Distributed_TwoInstancesOnOneBackingCache_ShareEntries()
    {
        var backing = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        var replicaA = new DistributedDedupeCache(backing);
        var replicaB = new DistributedDedupeCache(backing);

        await replicaA.SetAsync("k", AckCode.AE, s_window, CancellationToken.None);

        Assert.Multiple(async () =>
        {
            Assert.That(await replicaB.TryGetAsync("k", CancellationToken.None), Is.EqualTo(AckCode.AE));
            Assert.That(await replicaB.TryGetAsync("other", CancellationToken.None), Is.Null);
        });
    }

    [Test]
    public async Task Distributed_SetsAnAbsoluteExpiryOfTheWindow()
    {
        var backing = new RecordingDistributedCache();
        var cache = new DistributedDedupeCache(backing);

        await cache.SetAsync("k", AckCode.AA, TimeSpan.FromMinutes(7), CancellationToken.None);

        Assert.That(backing.LastOptions!.AbsoluteExpirationRelativeToNow, Is.EqualTo(TimeSpan.FromMinutes(7)));
    }

    [TestCase(new byte[] { })]
    [TestCase(new byte[] { 1, 2, 3 })]
    [TestCase(new byte[] { 88, 88 })]
    public async Task Distributed_UnrecognisedStoredValue_IsTreatedAsUnseen(byte[] value)
    {
        var backing = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        await backing.SetAsync("mllp:dedupe:k", value);
        var cache = new DistributedDedupeCache(backing);

        Assert.That(await cache.TryGetAsync("k", CancellationToken.None), Is.Null);
    }

    private sealed class RecordingDistributedCache : IDistributedCache
    {
        public DistributedCacheEntryOptions? LastOptions { get; private set; }

        public byte[]? Get(string key) => null;

        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => Task.FromResult<byte[]?>(null);

        public void Refresh(string key)
        {
        }

        public Task RefreshAsync(string key, CancellationToken token = default) => Task.CompletedTask;

        public void Remove(string key)
        {
        }

        public Task RemoveAsync(string key, CancellationToken token = default) => Task.CompletedTask;

        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => LastOptions = options;

        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default)
        {
            LastOptions = options;
            return Task.CompletedTask;
        }
    }
}
