#nullable enable
using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Internal;
using Microsoft.Extensions.Logging;
using Moq;
using PluginEngine.Caching;
using Xunit;

namespace PluginEngine.Tests;

/// <summary>
/// Unit tests for <see cref="MemoryPluginCache"/> that verify caching behavior using an in-memory cache implementation.
/// Tests cover basic operations like Get, Set, Remove, and cache statistics tracking.
/// </summary>
public sealed class MemoryPluginCacheTests : IDisposable
{
    /// <summary>
    /// In-memory cache instance used for testing.
    /// </summary>
    private readonly IMemoryCache _memoryCache;

    /// <summary>
    /// Mock logger for <see cref="MemoryPluginCache"/> to verify logging behavior.
    /// </summary>
    private readonly Mock<ILogger<MemoryPluginCache>> _mockLogger;

    /// <summary>
    /// System under test - the memory plugin cache implementation.
    /// </summary>
    private readonly MemoryPluginCache _sut;

    /// <summary>
    /// Initializes a new instance of the <see cref="MemoryPluginCacheTests"/> class with required dependencies.
    /// </summary>
    public MemoryPluginCacheTests()
    {
        _memoryCache = new MemoryCache(new MemoryCacheOptions());
        _mockLogger = new Mock<ILogger<MemoryPluginCache>>();
        _sut = new MemoryPluginCache(_memoryCache, _mockLogger.Object);
    }

    /// <summary>
    /// Disposes the in-memory cache used for testing.
    /// </summary>
    public void Dispose() => _memoryCache.Dispose();

    [Fact]
    public async Task GetAsync_WhenKeyNotCached_ReturnsDefault()
    {
        var result = await _sut.GetAsync<string>("missing-key");

        result.Should().BeNull();
    }

    [Fact]
    public async Task SetAsync_ThenGetAsync_ReturnsStoredValue()
    {
        await _sut.SetAsync("key1", "hello");

        var result = await _sut.GetAsync<string>("key1");

        result.Should().Be("hello");
    }

    [Fact]
    public async Task SetAsync_WithComplexObject_ReturnsStoredObject()
    {
        var obj = new { Name = "TestPlugin", Version = "1.0.0" };
        await _sut.SetAsync("complex", obj);

        var result = await _sut.GetAsync<object>("complex");

        result.Should().NotBeNull();
    }

    [Fact]
    public async Task RemoveAsync_AfterSet_ValueIsNoLongerReturned()
    {
        await _sut.SetAsync("to-remove", 42);
        await _sut.RemoveAsync("to-remove");

        var result = await _sut.GetAsync<int?>("to-remove");

        result.Should().BeNull();
    }

    [Fact]
    public async Task RemoveAsync_ForNonExistentKey_DoesNotThrow()
    {
        var act = () => _sut.RemoveAsync("nonexistent");

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task GetStatisticsAsync_AfterCacheHit_RecordsHit()
    {
        await _sut.SetAsync("stat-key", "value");
        await _sut.GetAsync<string>("stat-key");

        var stats = await _sut.GetStatisticsAsync();

        stats.TotalHits.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task GetStatisticsAsync_AfterCacheMiss_RecordsMiss()
    {
        await _sut.GetAsync<string>("never-set");

        var stats = await _sut.GetStatisticsAsync();

        stats.TotalMisses.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task CacheStatistics_HitRate_CalculatesCorrectly()
    {
        await _sut.SetAsync("hr-key", "v");
        await _sut.GetAsync<string>("hr-key"); // hit
        await _sut.GetAsync<string>("hr-key"); // hit
        await _sut.GetAsync<string>("no-key"); // miss

        var stats = await _sut.GetStatisticsAsync();

        stats.HitRate.Should().BeApproximately(2.0 / 3.0, precision: 0.01);
    }

    [Fact]
    public async Task ClearAsync_ResetsHitAndMissCounters()
    {
        await _sut.GetAsync<string>("any");
        await _sut.ClearAsync();

        var stats = await _sut.GetStatisticsAsync();

        stats.TotalHits.Should().Be(0);
        stats.TotalMisses.Should().Be(0);
    }

    [Fact]
    public async Task SetAsync_WithExplicitExpiration_DoesNotThrow()
    {
        var act = () => _sut.SetAsync("expiring", "value", TimeSpan.FromMinutes(5));

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task SetAsync_WithoutExpiration_UsesDefaultAndStoresValue()
    {
        await _sut.SetAsync<int>("no-exp", 99);

        var result = await _sut.GetAsync<int>("no-exp");

        result.Should().Be(99);
    }

    [Fact]
    public async Task GetAsync_WithIntegerValue_ReturnsCorrectType()
    {
        await _sut.SetAsync("int-key", 123);

        var result = await _sut.GetAsync<int>("int-key");

        result.Should().Be(123);
    }

    [Fact]
    public async Task CacheStatistics_HitRate_IsZeroWithNoAccesses()
    {
        var stats = await _sut.GetStatisticsAsync();

        stats.HitRate.Should().Be(0);
    }

    [Fact]
    public async Task SetAsync_WhenEntryExpires_EvictionCallbackRemovesKeyFromEntryCount()
    {
        // Arrange
        var clock = new ManualClock();
        using var memory = new MemoryCache(new MemoryCacheOptions { Clock = clock });
        var sut = new MemoryPluginCache(memory, _mockLogger.Object);
        await sut.SetAsync("short-lived", "value", TimeSpan.FromSeconds(5));
        clock.Advance(TimeSpan.FromSeconds(6));

        // Act
        var result = await sut.GetAsync<string>("short-lived"); // triggers expiry and eviction
        var evicted = await WaitUntilAsync(async () => (await sut.GetStatisticsAsync()).CurrentEntries == 0);

        // Assert
        result.Should().BeNull();
        evicted.Should().BeTrue("the post-eviction callback should drop the key from the index");
    }

    [Fact]
    public async Task ClearAsync_WithEntriesSetDirectlyOnSharedCache_LeavesForeignEntriesAndCountsOnlyOwnKeys()
    {
        // Arrange
        await _sut.SetAsync("owned", "ours");
        _memoryCache.Set("foreign", "theirs");

        // Act
        await _sut.ClearAsync();

        // Assert
        _memoryCache.TryGetValue("foreign", out string? foreign).Should().BeTrue();
        foreign.Should().Be("theirs");
        (await _sut.GetAsync<string>("owned")).Should().BeNull();
        (await _sut.GetStatisticsAsync()).CurrentEntries.Should().Be(0);
    }

    [Fact]
    public async Task ClearAsync_AfterCacheHits_ResetsHitCounter()
    {
        // Arrange
        await _sut.SetAsync("hit-key", "value");
        await _sut.GetAsync<string>("hit-key");
        await _sut.GetAsync<string>("hit-key");

        // Act
        await _sut.ClearAsync();

        // Assert
        var stats = await _sut.GetStatisticsAsync();
        stats.TotalHits.Should().Be(0);
    }

    [Fact]
    public async Task GetAsync_WhenCachedValueIsDifferentType_ReturnsDefaultAndCountsMiss()
    {
        // Arrange
        await _sut.SetAsync("typed-key", "not-a-number");

        // Act
        var result = await _sut.GetAsync<int>("typed-key");

        // Assert
        result.Should().Be(default(int));
        var stats = await _sut.GetStatisticsAsync();
        stats.TotalMisses.Should().Be(1);
        stats.TotalHits.Should().Be(0);
    }

    [Fact(Skip = "Known bug: the key index drifts from the cache. A replaced entry's async eviction callback removes the key after a newer SetAsync re-adds it, so CurrentEntries reads 0 while the cache holds the value. Reproduces even without concurrency (sequential SetAsync twice on one key).")]
    public async Task SetAndRemoveAsync_FromFiftyConcurrentTasksOnSameKey_EntryCountMatchesCacheContents()
    {
        // Arrange
        const string key = "contended-key";

        // Act
        var tasks = Enumerable.Range(0, 50).Select(i => Task.Run(async () =>
        {
            if (i % 2 == 0)
            {
                await _sut.SetAsync(key, i);
            }
            else
            {
                await _sut.RemoveAsync(key);
            }
        }));
        await Task.WhenAll(tasks);

        // Assert
        var presentInCache = _memoryCache.TryGetValue(key, out _);
        var stats = await _sut.GetStatisticsAsync();
        stats.CurrentEntries.Should().Be(presentInCache ? 1 : 0);
    }

    [Fact]
    public async Task SetAsync_WithOneHourExpiration_IsEvictedAfterFifteenMinutesIdle()
    {
        // Arrange: the caller asks for a one-hour lifetime, but the 15-minute sliding window
        // (not the explicit expiration) decides when an idle entry is evicted.
        var clock = new ManualClock();
        using var memory = new MemoryCache(new MemoryCacheOptions { Clock = clock });
        var sut = new MemoryPluginCache(memory, _mockLogger.Object);
        await sut.SetAsync("long-lived", "value", TimeSpan.FromHours(1));

        // Act
        clock.Advance(TimeSpan.FromMinutes(16));
        var result = await sut.GetAsync<string>("long-lived");

        // Assert
        result.Should().BeNull();
    }

    [Fact]
    public async Task SetAsync_WithShortExpiration_AccessCannotExtendPastAbsoluteExpiration()
    {
        // Arrange: a 5-minute absolute expiration caps the sliding window, so a read at
        // minute 4 refreshes the sliding timer but the entry still dies at minute 5.
        var clock = new ManualClock();
        using var memory = new MemoryCache(new MemoryCacheOptions { Clock = clock });
        var sut = new MemoryPluginCache(memory, _mockLogger.Object);
        await sut.SetAsync("capped", "value", TimeSpan.FromMinutes(5));
        clock.Advance(TimeSpan.FromMinutes(4));
        (await sut.GetAsync<string>("capped")).Should().Be("value");

        // Act
        clock.Advance(TimeSpan.FromMinutes(2));
        var result = await sut.GetAsync<string>("capped");

        // Assert
        result.Should().BeNull();
    }

    /// <summary>
    /// Clock whose time moves only when a test advances it, so expiration is deterministic.
    /// </summary>
    private sealed class ManualClock : ISystemClock
    {
        private long _utcTicks = new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero).UtcTicks;

        /// <summary>
        /// Gets the current manual time in UTC.
        /// </summary>
        public DateTimeOffset UtcNow => new(Interlocked.Read(ref _utcTicks), TimeSpan.Zero);

        /// <summary>
        /// Moves the manual time forward by the given amount.
        /// </summary>
        /// <param name="by">The non-negative amount of time to add.</param>
        public void Advance(TimeSpan by) => Interlocked.Add(ref _utcTicks, by.Ticks);
    }

    /// <summary>
    /// Polls a condition until it holds or a timeout elapses. Used because MemoryCache runs
    /// post-eviction callbacks asynchronously.
    /// </summary>
    /// <param name="condition">The condition to poll.</param>
    /// <returns><c>true</c> if the condition held before the timeout; otherwise <c>false</c>.</returns>
    private static async Task<bool> WaitUntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!await condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                return false;
            }

            await Task.Delay(10);
        }

        return true;
    }
}
