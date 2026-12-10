using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using PluginEngine.Domain.Entities;
using PluginEngine.Middleware;
using PluginEngine.Tests;
using Xunit;

namespace PluginEngine.Tests;

/// <summary>
/// Tests for the CachingMiddleware class.
/// </summary>
public class CachingMiddlewareTests
{
    [Fact]
    /// <summary>Verifies that the middleware works correctly for the GetMetadata operation.</summary>
    public async Task HappyPath_GetMetadata()
    {
        // Arrange
        var context = CreateContext(new Plugin { Id = Guid.NewGuid(), Name = "TestPlugin" }, "GetMetadata");
        var calls = 0;
        PluginOperationDelegate next = ctx => { calls++; ctx.IsSuccessful = true; return Task.CompletedTask; };
        var cachingMiddleware = new CachingMiddleware(new MemoryCache(new MemoryCacheOptions()), TimeSpan.FromMinutes(5));

        // Act
        await cachingMiddleware.InvokeAsync(context, next);

        // Assert
        Assert.True(context.IsSuccessful);
        Assert.Null(context.Exception);
        Assert.Equal(1, calls);
        Assert.False(context.Metadata.ContainsKey("cached"));
    }

    [Fact]
    /// <summary>Verifies that the middleware works correctly for the ResolveDependencies operation.</summary>
    public async Task HappyPath_ResolveDependencies()
    {
        // Arrange
        var context = CreateContext(new Plugin { Id = Guid.NewGuid(), Name = "TestPlugin" }, "ResolveDependencies");
        var calls = 0;
        PluginOperationDelegate next = ctx => { calls++; ctx.IsSuccessful = true; return Task.CompletedTask; };
        var cachingMiddleware = new CachingMiddleware(new MemoryCache(new MemoryCacheOptions()), TimeSpan.FromMinutes(5));

        // Act
        await cachingMiddleware.InvokeAsync(context, next);

        // Assert
        Assert.True(context.IsSuccessful);
        Assert.Null(context.Exception);
        Assert.Equal(1, calls);
        Assert.False(context.Metadata.ContainsKey("cached"));
    }

    [Fact]
    /// <summary>Verifies that the middleware works correctly for the ValidateVersion operation.</summary>
    public async Task HappyPath_ValidateVersion()
    {
        // Arrange
        var context = CreateContext(new Plugin { Id = Guid.NewGuid(), Name = "TestPlugin" }, "ValidateVersion");
        var calls = 0;
        PluginOperationDelegate next = ctx => { calls++; ctx.IsSuccessful = true; return Task.CompletedTask; };
        var cachingMiddleware = new CachingMiddleware(new MemoryCache(new MemoryCacheOptions()), TimeSpan.FromMinutes(5));

        // Act
        await cachingMiddleware.InvokeAsync(context, next);

        // Assert
        Assert.True(context.IsSuccessful);
        Assert.Null(context.Exception);
        Assert.Equal(1, calls);
        Assert.False(context.Metadata.ContainsKey("cached"));
    }

    [Fact]
    /// <summary>Verifies that the middleware throws an ArgumentNullException when the context is null.</summary>
    public async Task EdgeCase_NullContext()
    {
        // Arrange
        PluginOperationDelegate next = ctx => Task.CompletedTask;
        var cachingMiddleware = new CachingMiddleware(new MemoryCache(new MemoryCacheOptions()), TimeSpan.FromMinutes(5));

        // Act and Assert
        await Assert.ThrowsAsync<ArgumentNullException>(() => cachingMiddleware.InvokeAsync(null!, next));
    }

    [Fact]
    /// <summary>Verifies that the middleware throws an ArgumentNullException when the next delegate is null.</summary>
    public async Task EdgeCase_NullNext()
    {
        // Arrange
        var context = CreateContext(new Plugin { Id = Guid.NewGuid(), Name = "TestPlugin" }, "GetMetadata");
        var cachingMiddleware = new CachingMiddleware(new MemoryCache(new MemoryCacheOptions()), TimeSpan.FromMinutes(5));

        // Act and Assert
        await Assert.ThrowsAsync<ArgumentNullException>(() => cachingMiddleware.InvokeAsync(context, null!));
    }

    [Fact]
    /// <summary>Verifies that an operation type that is not cachable is passed to next without being cached.</summary>
    public async Task Invoke_InvalidOperationType_PassesThroughWithoutCaching()
    {
        // Arrange
        var context = CreateContext(new Plugin { Id = Guid.NewGuid(), Name = "TestPlugin" }, "InvalidOperation");
        var calls = 0;
        PluginOperationDelegate next = ctx => { calls++; ctx.IsSuccessful = false; return Task.CompletedTask; };
        var cachingMiddleware = new CachingMiddleware(new MemoryCache(new MemoryCacheOptions()), TimeSpan.FromMinutes(5));

        // Act
        await cachingMiddleware.InvokeAsync(context, next);
        await cachingMiddleware.InvokeAsync(context, next);

        // Assert
        Assert.Equal(2, calls);
        Assert.False(context.IsSuccessful);
        Assert.False(context.Metadata.ContainsKey("cached"));
    }

    [Fact]
    /// <summary>Verifies that different metadata values for the same operation are cached as separate entries.</summary>
    public async Task Invoke_DifferentMetadataValues_CachesEachEntrySeparately()
    {
        // Arrange
        var plugin = new Plugin { Id = Guid.NewGuid(), Name = "TestPlugin" };
        var calls = 0;
        PluginOperationDelegate next = ctx =>
        {
            calls++;
            ctx.IsSuccessful = true;
            ctx.Metadata["resolved"] = $"result-for-{ctx.Metadata["version"]}";
            return Task.CompletedTask;
        };
        var cachingMiddleware = new CachingMiddleware(new MemoryCache(new MemoryCacheOptions()), TimeSpan.FromMinutes(5));
        var first = CreateContext(plugin, "ValidateVersion", ("version", "1.0"));
        var second = CreateContext(plugin, "ValidateVersion", ("version", "2.0"));

        // Act
        await cachingMiddleware.InvokeAsync(first, next);
        await cachingMiddleware.InvokeAsync(second, next);

        // Assert
        Assert.Equal(2, calls);
        Assert.Equal("result-for-2.0", second.Metadata["resolved"]);
        Assert.False(second.Metadata.ContainsKey("cached"));
    }

    [Fact]
    /// <summary>Verifies that a repeated identical operation is served from the cache with its result restored.</summary>
    public async Task Invoke_RepeatedIdenticalOperation_HitsCacheAndRestoresResult()
    {
        // Arrange
        var plugin = new Plugin { Id = Guid.NewGuid(), Name = "TestPlugin" };
        var calls = 0;
        PluginOperationDelegate next = ctx =>
        {
            calls++;
            ctx.IsSuccessful = true;
            ctx.Metadata["resolved"] = "value";
            return Task.CompletedTask;
        };
        var cachingMiddleware = new CachingMiddleware(new MemoryCache(new MemoryCacheOptions()), TimeSpan.FromMinutes(5));
        var first = CreateContext(plugin, "ResolveDependencies", ("version", "1.0"));
        var second = CreateContext(plugin, "ResolveDependencies", ("version", "1.0"));

        // Act
        await cachingMiddleware.InvokeAsync(first, next);
        await cachingMiddleware.InvokeAsync(second, next);

        // Assert
        Assert.Equal(1, calls);
        Assert.True(second.IsSuccessful);
        Assert.Equal("value", second.Metadata["resolved"]);
        Assert.True((bool)second.Metadata["cached"]);
    }

    [Fact]
    /// <summary>Verifies that a rate-limit metadata entry does not change the cache key and so does not break cache hits.</summary>
    public async Task Invoke_RateLimitMetadataChanges_StillHitsCache()
    {
        // Arrange
        var plugin = new Plugin { Id = Guid.NewGuid(), Name = "TestPlugin" };
        var calls = 0;
        PluginOperationDelegate next = ctx => { calls++; ctx.IsSuccessful = true; return Task.CompletedTask; };
        var cachingMiddleware = new CachingMiddleware(new MemoryCache(new MemoryCacheOptions()), TimeSpan.FromMinutes(5));
        var first = CreateContext(plugin, "GetMetadata", ("rate_limit_remaining", 5));
        var second = CreateContext(plugin, "GetMetadata", ("rate_limit_remaining", 4));

        // Act
        await cachingMiddleware.InvokeAsync(first, next);
        await cachingMiddleware.InvokeAsync(second, next);

        // Assert
        Assert.Equal(1, calls);
        Assert.True(second.IsSuccessful);
        Assert.True((bool)second.Metadata["cached"]);
    }

    [Fact]
    /// <summary>Verifies that invalidating a plugin removes its cached entries and leaves other plugins' entries intact.</summary>
    public async Task InvalidatePluginCache_RemovesOnlyThatPluginsEntries()
    {
        // Arrange
        var pluginA = new Plugin { Id = Guid.NewGuid(), Name = "PluginA" };
        var pluginB = new Plugin { Id = Guid.NewGuid(), Name = "PluginB" };
        var calls = new Dictionary<string, int>(StringComparer.Ordinal);
        PluginOperationDelegate next = ctx =>
        {
            calls[ctx.Plugin.Name] = calls.GetValueOrDefault(ctx.Plugin.Name) + 1;
            ctx.IsSuccessful = true;
            return Task.CompletedTask;
        };
        var cachingMiddleware = new CachingMiddleware(new MemoryCache(new MemoryCacheOptions()), TimeSpan.FromMinutes(5));
        await cachingMiddleware.InvokeAsync(CreateContext(pluginA, "GetMetadata", ("version", "1.0")), next);
        await cachingMiddleware.InvokeAsync(CreateContext(pluginB, "GetMetadata", ("version", "1.0")), next);

        // Act
        cachingMiddleware.InvalidatePluginCache(pluginA.Id);
        await cachingMiddleware.InvokeAsync(CreateContext(pluginA, "GetMetadata", ("version", "1.0")), next);
        await cachingMiddleware.InvokeAsync(CreateContext(pluginB, "GetMetadata", ("version", "1.0")), next);

        // Assert
        Assert.Equal(2, calls["PluginA"]);
        Assert.Equal(1, calls["PluginB"]);
    }

    private static PluginOperationContext CreateContext(
        Plugin plugin,
        string operationType,
        params (string Key, object Value)[] metadata)
    {
        var context = new PluginOperationContext
        {
            Plugin = plugin,
            OperationType = operationType
        };

        foreach (var (key, value) in metadata)
        {
            context.Metadata[key] = value;
        }

        return context;
    }
}
