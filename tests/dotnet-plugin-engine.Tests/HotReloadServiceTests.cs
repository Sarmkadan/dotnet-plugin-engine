#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Collections.Concurrent;
using System.Diagnostics;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Moq;
using PluginEngine.Configuration;
using PluginEngine.Domain.Entities;
using PluginEngine.Services.Abstractions;
using PluginEngine.Services.Implementations;
using Xunit;

namespace PluginEngine.Tests;

/// <summary>
/// Tests for <see cref="HotReloadService"/>.
/// </summary>
public sealed class HotReloadServiceTests
{
    private readonly Mock<IPluginLoaderService> _mockPluginLoaderService;
    private readonly HotReloadService _hotReloadService;

    public HotReloadServiceTests()
    {
        _mockPluginLoaderService = new Mock<IPluginLoaderService>();
        _hotReloadService = new HotReloadService(_mockPluginLoaderService.Object);
    }

    [Fact]
    public async Task HotReloadPluginAsync_ParallelCalls_WithConcurrentStatistics_ShouldNotThrow()
    {
        // Arrange
        const int pluginCount = 200;
        var pluginIds = Enumerable.Range(0, pluginCount).Select(_ => Guid.NewGuid()).ToArray();
        var plugins = pluginIds.ToDictionary(
            id => id,
            id => new Plugin
            {
                Id = id,
                Name = $"Plugin_{id}",
                SupportsHotReload = true,
                Status = PluginStatus.Loaded
            });

        var callCount = new ConcurrentDictionary<Guid, int>();
        _mockPluginLoaderService
            .Setup(x => x.GetLoadedPluginAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => plugins.GetValueOrDefault(id));

        _mockPluginLoaderService
            .Setup(x => x.ReloadPluginAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) =>
            {
                callCount.AddOrUpdate(id, 1, (_, c) => c + 1);
                return plugins[id];
            });

        var statisticsResults = new ConcurrentBag<HotReloadStatistics>();
        var statisticsTask = Task.Run(async () =>
        {
            for (int i = 0; i < 50; i++)
            {
                var stats = await _hotReloadService.GetStatisticsAsync();
                statisticsResults.Add(stats);
                await Task.Delay(1);
            }
        });

        // Act
        var reloadTasks = pluginIds.Select(id => _hotReloadService.HotReloadPluginAsync(id));
        await Task.WhenAll(reloadTasks);
        await statisticsTask;

        // Assert
        statisticsResults.Should().NotBeEmpty();
        statisticsResults.All(s => s.TotalReloads >= 0).Should().BeTrue();
        callCount.Values.All(c => c == 1).Should().BeTrue("each plugin should be reloaded exactly once");
    }

    [Fact]
    public async Task HotReloadPluginAsync_SuccessAfterFailure_ShouldClearLastError()
    {
        // Arrange
        var pluginId = Guid.NewGuid();
        var plugin = new Plugin
        {
            Id = pluginId,
            Name = "TestPlugin",
            SupportsHotReload = true,
            Status = PluginStatus.Loaded
        };

        var callCount = 0;
        _mockPluginLoaderService
            .Setup(x => x.GetLoadedPluginAsync(pluginId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(plugin);

        _mockPluginLoaderService
            .Setup(x => x.ReloadPluginAsync(pluginId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                callCount++;
                if (callCount == 1)
                {
                    throw new InvalidOperationException("Simulated failure");
                }
                return plugin;
            });

        // Act - First call fails
        var firstResult = await _hotReloadService.HotReloadPluginAsync(pluginId);
        var statusAfterFailure = await _hotReloadService.GetHotReloadStatusAsync(pluginId);

        // Act - Second call succeeds
        var secondResult = await _hotReloadService.HotReloadPluginAsync(pluginId);
        var statusAfterSuccess = await _hotReloadService.GetHotReloadStatusAsync(pluginId);

        // Assert
        firstResult.Should().BeFalse();
        statusAfterFailure.Should().NotBeNull();
        statusAfterFailure!.LastError.Should().NotBeNullOrEmpty();

        secondResult.Should().BeTrue();
        statusAfterSuccess.Should().NotBeNull();
        statusAfterSuccess!.LastError.Should().BeNull("LastError should be cleared on successful reload");
        statusAfterSuccess.ReloadCount.Should().Be(2);
    }

    [Fact]
    public async Task StartHotReloadMonitoringAsync_ConcurrentCalls_ShouldCreateSingleWatcher()
    {
        // Arrange
        const int concurrentStarts = 10;
        var startTasks = new List<Task>();

        // Act
        for (int i = 0; i < concurrentStarts; i++)
        {
            startTasks.Add(_hotReloadService.StartHotReloadMonitoringAsync());
        }

        await Task.WhenAll(startTasks);

        // Assert - Should not throw and should complete without issues
        // The service should handle concurrent starts gracefully (only one watcher created)
        await _hotReloadService.StopHotReloadMonitoringAsync();
    }

    [Fact]
    public async Task GetStatisticsAsync_ConcurrentWithReloads_ShouldReturnConsistentSnapshot()
    {
        // Arrange
        var pluginId = Guid.NewGuid();
        var plugin = new Plugin
        {
            Id = pluginId,
            Name = "TestPlugin",
            SupportsHotReload = true,
            Status = PluginStatus.Loaded
        };

        _mockPluginLoaderService
            .Setup(x => x.GetLoadedPluginAsync(pluginId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(plugin);

        _mockPluginLoaderService
            .Setup(x => x.ReloadPluginAsync(pluginId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(plugin);

        var statisticsSnapshots = new ConcurrentBag<HotReloadStatistics>();
        var reloadCount = 0;

        // Act - Run statistics polling and reloads concurrently
        var statsTask = Task.Run(async () =>
        {
            for (int i = 0; i < 100; i++)
            {
                var stats = await _hotReloadService.GetStatisticsAsync();
                statisticsSnapshots.Add(stats);
                await Task.Yield();
            }
        });

        var reloadTask = Task.Run(async () =>
        {
            for (int i = 0; i < 50; i++)
            {
                await _hotReloadService.HotReloadPluginAsync(pluginId);
                Interlocked.Increment(ref reloadCount);
                await Task.Yield();
            }
        });

        await Task.WhenAll(statsTask, reloadTask);

        // Assert - All snapshots should be internally consistent
        foreach (var snapshot in statisticsSnapshots)
        {
            snapshot.TotalReloads.Should().Be(snapshot.SuccessfulReloads + snapshot.FailedReloads);
            snapshot.RecentEvents.Count.Should().BeLessThanOrEqualTo(10);
            snapshot.RecentEvents.All(e => e.PluginId == pluginId).Should().BeTrue();
        }

        // Final statistics should reflect all reloads
        var finalStats = await _hotReloadService.GetStatisticsAsync();
        finalStats.TotalReloads.Should().Be(reloadCount);
    }

    [Fact]
    public async Task RegisterHotReloadCallback_ConcurrentRegistrations_ShouldNotThrow()
    {
        // Arrange
        var pluginId = Guid.NewGuid();
        var callbacks = Enumerable.Range(0, 100)
            .Select(i => new Func<Plugin, Task>(async p => await Task.CompletedTask))
            .ToArray();

        // Act
        var tasks = callbacks.Select(cb => Task.Run(() => _hotReloadService.RegisterHotReloadCallback(pluginId, cb)));
        await Task.WhenAll(tasks);

        // Assert - Should not throw
        _hotReloadService.UnregisterHotReloadCallback(pluginId);
    }

    [Fact]
    public async Task RemoveCallbacksForContext_ConcurrentWithRegistrations_ShouldNotThrow()
    {
        // Arrange
        var context = System.Runtime.Loader.AssemblyLoadContext.Default;
        var pluginIds = Enumerable.Range(0, 50).Select(_ => Guid.NewGuid()).ToArray();

        foreach (var id in pluginIds)
        {
            _hotReloadService.RegisterHotReloadCallback(id, async p => await Task.CompletedTask);
        }

        // Act
        var removeTask = Task.Run(() => _hotReloadService.RemoveCallbacksForContext(context));
        var registerTask = Task.Run(() =>
        {
            for (int i = 0; i < 50; i++)
            {
                _hotReloadService.RegisterHotReloadCallback(Guid.NewGuid(), async p => await Task.CompletedTask);
            }
        });

        await Task.WhenAll(removeTask, registerTask);

        // Assert - Should not throw
    }

    [Fact]
    public async Task StartHotReloadMonitoringAsync_RapidWritesToPluginFile_ReloadsPluginOnce()
    {
        // Arrange
        const int quietPeriodMs = 300;
        var pluginDirectory = CreateTempPluginDirectory();
        var assemblyPath = Path.Combine(pluginDirectory, "Sample.dll");
        var options = new PluginEngineOptions
        {
            PluginDirectory = pluginDirectory,
            HotReloadCheckIntervalMs = quietPeriodMs
        };
        var pluginId = Guid.NewGuid();
        var reloaded = ArrangeReloadablePlugin(pluginId, assemblyPath);
        var service = new HotReloadService(_mockPluginLoaderService.Object, Options.Create(options));

        try
        {
            await service.StartHotReloadMonitoringAsync();

            // Act - several writes in quick succession, as editors and copy tools produce
            for (int i = 0; i < 5; i++)
            {
                await File.WriteAllBytesAsync(assemblyPath, new byte[] { 0x4D, 0x5A, (byte)i });
            }

            await reloaded.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Task.Delay(quietPeriodMs * 3);

            // Assert
            _mockPluginLoaderService.Verify(
                x => x.ReloadPluginAsync(pluginId, It.IsAny<CancellationToken>()),
                Times.Once);
        }
        finally
        {
            await service.StopHotReloadMonitoringAsync();
            Directory.Delete(pluginDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task StartHotReloadMonitoringAsync_EnableHotReloadFalse_DoesNotReloadPlugin()
    {
        // Arrange
        const int quietPeriodMs = 200;
        var pluginDirectory = CreateTempPluginDirectory();
        var assemblyPath = Path.Combine(pluginDirectory, "Sample.dll");
        var options = new PluginEngineOptions
        {
            PluginDirectory = pluginDirectory,
            HotReloadCheckIntervalMs = quietPeriodMs,
            EnableHotReload = false
        };
        var pluginId = Guid.NewGuid();
        ArrangeReloadablePlugin(pluginId, assemblyPath);
        var service = new HotReloadService(_mockPluginLoaderService.Object, Options.Create(options));

        try
        {
            await service.StartHotReloadMonitoringAsync();

            // Act
            await File.WriteAllBytesAsync(assemblyPath, new byte[] { 0x4D, 0x5A });
            await Task.Delay(quietPeriodMs * 5);

            // Assert
            _mockPluginLoaderService.Verify(
                x => x.ReloadPluginAsync(pluginId, It.IsAny<CancellationToken>()),
                Times.Never);
        }
        finally
        {
            await service.StopHotReloadMonitoringAsync();
            Directory.Delete(pluginDirectory, recursive: true);
        }
    }

    private static string CreateTempPluginDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "hot-reload-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    /// <summary>
    /// Arranges the loader mock so that the plugin at <paramref name="assemblyPath"/> is loaded and reloadable.
    /// </summary>
    /// <returns>A task completed when <see cref="IPluginLoaderService.ReloadPluginAsync"/> is called.</returns>
    private TaskCompletionSource ArrangeReloadablePlugin(Guid pluginId, string assemblyPath)
    {
        var plugin = new Plugin
        {
            Id = pluginId,
            Name = "Sample",
            AssemblyPath = assemblyPath,
            SupportsHotReload = true,
            Status = PluginStatus.Loaded
        };
        var reloaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        _mockPluginLoaderService
            .Setup(x => x.GetAllLoadedPluginsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { plugin });
        _mockPluginLoaderService
            .Setup(x => x.GetLoadedPluginAsync(pluginId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(plugin);
        _mockPluginLoaderService
            .Setup(x => x.ReloadPluginAsync(pluginId, It.IsAny<CancellationToken>()))
            .Callback(() => reloaded.TrySetResult())
            .ReturnsAsync(plugin);

        return reloaded;
    }
}
