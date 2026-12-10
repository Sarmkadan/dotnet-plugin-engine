#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Diagnostics;
using FluentAssertions;
using PluginEngine.Domain.Entities;
using PluginEngine.Middleware;
using Xunit;

namespace PluginEngine.Tests;

public sealed class RateLimitMiddlewareTests
{
    private const string RemainingKey = "rate_limit_remaining";

    private static Plugin CreatePlugin() => new() { Id = Guid.NewGuid(), Name = "RateLimitedPlugin" };

    private static PluginOperationContext CreateContext(Plugin plugin) => new()
    {
        Plugin = plugin,
        OperationType = "Load"
    };

    private static PluginOperationDelegate BuildPipeline(int maxTokensPerSecond, int windowSizeSeconds = 1)
    {
        return new PluginMiddlewarePipeline()
            .UseRateLimit(maxTokensPerSecond, windowSizeSeconds)
            .Build();
    }

    [Fact]
    public async Task UseRateLimit_ThirdCallWithCapacityTwo_IsRejected()
    {
        // Arrange
        var plugin = CreatePlugin();
        var pipeline = BuildPipeline(2);

        // Act
        await pipeline(CreateContext(plugin));
        await pipeline(CreateContext(plugin));
        var third = () => pipeline(CreateContext(plugin));

        // Assert
        await third.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task UseRateLimit_HundredParallelCallsWithCapacityTen_SucceedExactlyTen()
    {
        // Arrange
        var plugin = CreatePlugin();
        // A long window keeps refill from adding tokens while the parallel calls run.
        var pipeline = BuildPipeline(10, windowSizeSeconds: 60);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<bool> CallAsync()
        {
            await gate.Task;
            try
            {
                await pipeline(CreateContext(plugin));
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        var calls = Enumerable.Range(0, 100)
            .Select(_ => Task.Run(CallAsync))
            .ToArray();

        // Act
        gate.SetResult();
        var results = await Task.WhenAll(calls);

        // Assert
        results.Count(succeeded => succeeded).Should().Be(10);
    }

    [Fact]
    public async Task InvokeAsync_CapacityFivePerTenSeconds_EventuallyRefills()
    {
        // Arrange
        var plugin = CreatePlugin();
        var pipeline = BuildPipeline(5, windowSizeSeconds: 10);

        for (var i = 0; i < 5; i++)
        {
            await pipeline(CreateContext(plugin));
        }

        // Act: the bucket is empty now.
        var exhausted = () => pipeline(CreateContext(plugin));
        await exhausted.Should().ThrowAsync<InvalidOperationException>();

        // Refill is 0.5 tokens/s, so one token returns after about 2 seconds.
        var deadline = Stopwatch.GetTimestamp() + 15 * Stopwatch.Frequency;
        var refilled = false;
        while (!refilled && Stopwatch.GetTimestamp() < deadline)
        {
            try
            {
                await pipeline(CreateContext(plugin));
                refilled = true;
            }
            catch (InvalidOperationException)
            {
                await Task.Delay(100);
            }
        }

        // Assert
        refilled.Should().BeTrue();
    }

    [Fact]
    public async Task InvokeAsync_CapacityThree_ReportsRemainingTokensInMetadata()
    {
        // Arrange
        var plugin = CreatePlugin();
        var pipeline = BuildPipeline(3, windowSizeSeconds: 60);

        var first = CreateContext(plugin);
        var second = CreateContext(plugin);
        var third = CreateContext(plugin);
        var rejected = CreateContext(plugin);

        // Act
        await pipeline(first);
        await pipeline(second);
        await pipeline(third);
        var act = () => pipeline(rejected);

        // Assert
        first.Metadata[RemainingKey].Should().Be(2);
        second.Metadata[RemainingKey].Should().Be(1);
        third.Metadata[RemainingKey].Should().Be(0);
        await act.Should().ThrowAsync<InvalidOperationException>();
        rejected.Metadata.Should().NotContainKey(RemainingKey);
    }
}
