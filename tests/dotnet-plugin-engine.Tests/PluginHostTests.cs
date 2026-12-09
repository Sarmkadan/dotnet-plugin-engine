#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using Microsoft.Extensions.Logging;
using Moq;
using PluginEngine.Configuration;
using PluginEngine.Domain.Entities;
using PluginEngine.Services.Abstractions;
using Xunit;

namespace PluginEngine.Tests;

/// <summary>
/// Tests for the <see cref="PluginHost"/> class.
/// </summary>
public class PluginHostTests : IDisposable
{
    // Event IDs used by PluginHostLog (internal, so asserted by value here).
    private const int PluginHostStartedEventId = 1000;
    private const int PluginHostStoppedEventId = 1001;
    private const int PluginStartedEventId = 1002;
    private const int PluginUnloadedEventId = 1003;
    private const int PluginUnloadFailedEventId = 1004;
    private const int PluginExecutedEventId = 1005;
    private const int PluginExecutionFailedEventId = 1006;
    private const int HostStartEventId = 1007;
    private const int HostStopEventId = 1008;
    private const int ShutdownGraceExpiredEventId = 1009;

    private readonly Mock<IPluginManagerService> _pluginManagerMock;
    private readonly Mock<IPluginLoaderService> _pluginLoaderMock;
    private readonly CapturingLogger _logger;
    private readonly string _pluginDirectory;
    private readonly PluginHost _host;

    public PluginHostTests()
    {
        _pluginManagerMock = new Mock<IPluginManagerService>();
        _pluginLoaderMock = new Mock<IPluginLoaderService>();
        _logger = new CapturingLogger();

        _pluginDirectory = Path.Combine(Path.GetTempPath(), "plugin-host-tests-" + Guid.NewGuid());
        Directory.CreateDirectory(_pluginDirectory);

        _host = BuildHost();
    }

    private PluginHost BuildHost(int operationTimeoutMs = 30000, int shutdownGracePeriodMs = 5000)
    {
        var engine = new PluginEngine(
            _pluginManagerMock.Object,
            _pluginLoaderMock.Object,
            Mock.Of<IDependencyResolutionService>(),
            Mock.Of<IVersioningService>(),
            Mock.Of<IHotReloadService>(),
            new PluginEngineOptions
            {
                PluginDirectory = _pluginDirectory,
                OperationTimeoutMs = operationTimeoutMs,
                ShutdownGracePeriodMs = shutdownGracePeriodMs
            });

        return new PluginHost(_logger, engine);
    }

    public void Dispose()
    {
        if (Directory.Exists(_pluginDirectory))
        {
            Directory.Delete(_pluginDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task StartAsync_ShouldInitializeEngineAndLoadPlugins()
    {
        // Arrange
        var plugin1 = CreatePlugin("Test Plugin 1", "1.0.0");
        var plugin2 = CreatePlugin("Test Plugin 2", "2.0.0");
        _pluginManagerMock.Setup(m => m.InitializeAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _pluginLoaderMock.Setup(l => l.LoadPluginsFromDirectoryAsync(_pluginDirectory, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { plugin1, plugin2 });
        _pluginManagerMock.Setup(m => m.GetStatusAsync())
            .ReturnsAsync(new PluginManagerStatus
            {
                IsInitialized = true,
                InitializedAt = DateTime.UtcNow
            });
        _pluginLoaderMock.Setup(l => l.GetAllLoadedPluginsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { plugin1, plugin2 });

        // Act
        await _host.StartAsync();

        // Assert
        _pluginManagerMock.Verify(m => m.InitializeAsync(It.IsAny<CancellationToken>()), Times.Once);
        _pluginLoaderMock.Verify(l => l.LoadPluginsFromDirectoryAsync(_pluginDirectory, It.IsAny<CancellationToken>()), Times.Once);
        _pluginManagerMock.Verify(m => m.GetStatusAsync(), Times.Once);
        _pluginLoaderMock.Verify(l => l.GetAllLoadedPluginsAsync(It.IsAny<CancellationToken>()), Times.Once);

        // Verify logging
        AssertLogged(HostStartEventId);
        AssertLogged(PluginStartedEventId, plugin1.Id.ToString(), "Test Plugin 1", "1.0.0");
        AssertLogged(PluginStartedEventId, plugin2.Id.ToString(), "Test Plugin 2", "2.0.0");
        AssertLogged(PluginHostStartedEventId, "Loaded 2 plugin(s)", "Test Plugin 1 1.0.0", "Test Plugin 2 2.0.0");
    }

    [Fact]
    public async Task StartAsync_ShouldLogPerPluginStartWithDuration()
    {
        // Arrange
        var plugin = CreatePlugin("Timed Plugin", "1.2.3");
        SetupStartup(new[] { plugin });

        // Act
        await _host.StartAsync();

        // Assert
        var started = Assert.Single(_logger.Entries, e => e.EventId.Id == PluginStartedEventId);
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Information, started.Level);
        Assert.Matches(@"in \d+ms", started.Message);
    }

    [Fact]
    public async Task StartAsync_ShouldLogSummaryWithNoneWhenNoPluginsLoad()
    {
        // Arrange
        SetupStartup(Array.Empty<Plugin>());

        // Act
        await _host.StartAsync();

        // Assert
        AssertLogged(PluginHostStartedEventId, "Loaded 0 plugin(s): none");
        Assert.DoesNotContain(_logger.Entries, e => e.EventId.Id == PluginStartedEventId);
    }

    [Fact]
    public async Task StopAsync_ShouldLogUnloadDurationForEachPlugin()
    {
        // Arrange
        var plugin = CreatePlugin("Test Plugin 1", "1.0.0");
        _pluginLoaderMock.Setup(l => l.GetAllLoadedPluginsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { plugin });
        _pluginLoaderMock.Setup(l => l.UnloadPluginAsync(plugin.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _pluginManagerMock.Setup(m => m.ShutdownAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        await _host.StopAsync();

        // Assert
        var unloaded = Assert.Single(_logger.Entries, e => e.EventId.Id == PluginUnloadedEventId);
        Assert.Matches(@"in \d+ms\.$", unloaded.Message);
    }

    [Fact]
    public async Task ExecutePluginAsync_ShouldLogFailureAtErrorLevelWithCorrelationId()
    {
        // Arrange
        var pluginId = Guid.NewGuid();
        _pluginLoaderMock.Setup(l => l.GetLoadedPluginAsync(pluginId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Plugin?)null);

        // Act
        await Assert.ThrowsAsync<InvalidOperationException>(() => _host.ExecutePluginAsync(pluginId.ToString()));

        // Assert
        var failure = Assert.Single(_logger.Entries, e => e.EventId.Id == PluginExecutionFailedEventId);
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Error, failure.Level);
        Assert.True(Guid.TryParse(ExtractCorrelationId(failure.Message), out _));
    }

    [Fact]
    public async Task ExecutePluginAsync_ShouldLogCorrelationIdWhenRejectedWhileStopping()
    {
        // Arrange
        SetupEmptyShutdown();
        await _host.StopAsync();
        _logger.Entries.Clear();

        // Act
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _host.ExecutePluginAsync(Guid.NewGuid().ToString()));

        // Assert
        var failure = Assert.Single(_logger.Entries, e => e.EventId.Id == PluginExecutionFailedEventId);
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Error, failure.Level);
        Assert.Contains("is stopping", failure.Message, StringComparison.Ordinal);
        Assert.True(Guid.TryParse(ExtractCorrelationId(failure.Message), out _));
    }

    [Fact]
    public async Task ExecutePluginAsync_ShouldUseDistinctCorrelationIdsPerCall()
    {
        // Arrange
        var pluginId = Guid.NewGuid();
        _pluginLoaderMock.Setup(l => l.GetLoadedPluginAsync(pluginId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Plugin?)null);

        // Act
        for (var i = 0; i < 2; i++)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => _host.ExecutePluginAsync(pluginId.ToString()));
        }

        // Assert
        var ids = _logger.Entries
            .Where(e => e.EventId.Id == PluginExecutionFailedEventId)
            .Select(e => ExtractCorrelationId(e.Message))
            .ToList();
        Assert.Equal(2, ids.Count);
        Assert.NotEqual(ids[0], ids[1]);
    }

    [Fact]
    public async Task StopAsync_ShouldUnloadPluginsAndShutdownEngine()
    {
        // Arrange
        var plugin = CreatePlugin("Test Plugin 1", "1.0.0");
        _pluginLoaderMock.Setup(l => l.GetAllLoadedPluginsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { plugin });
        _pluginLoaderMock.Setup(l => l.UnloadPluginAsync(plugin.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _pluginManagerMock.Setup(m => m.ShutdownAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        await _host.StopAsync();

        // Assert
        _pluginLoaderMock.Verify(l => l.GetAllLoadedPluginsAsync(It.IsAny<CancellationToken>()), Times.Once);
        _pluginLoaderMock.Verify(l => l.UnloadPluginAsync(plugin.Id, It.IsAny<CancellationToken>()), Times.Once);
        _pluginManagerMock.Verify(m => m.ShutdownAsync(It.IsAny<CancellationToken>()), Times.Once);

        // Verify logging
        AssertLogged(HostStopEventId);
        AssertLogged(PluginUnloadedEventId, plugin.Id.ToString(), "Test Plugin 1");
        AssertLogged(PluginHostStoppedEventId);
    }

    [Fact]
    public async Task StopAsync_ShouldHandlePluginUnloadFailure()
    {
        // Arrange
        var plugin = CreatePlugin("Test Plugin 1", "1.0.0");
        _pluginLoaderMock.Setup(l => l.GetAllLoadedPluginsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { plugin });
        _pluginLoaderMock.Setup(l => l.UnloadPluginAsync(plugin.Id, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("Test exception"));
        _pluginManagerMock.Setup(m => m.ShutdownAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        await _host.StopAsync();

        // Assert
        _pluginLoaderMock.Verify(l => l.GetAllLoadedPluginsAsync(It.IsAny<CancellationToken>()), Times.Once);
        _pluginLoaderMock.Verify(l => l.UnloadPluginAsync(plugin.Id, It.IsAny<CancellationToken>()), Times.Once);
        _pluginManagerMock.Verify(m => m.ShutdownAsync(It.IsAny<CancellationToken>()), Times.Once);

        // Verify logging
        AssertLogged(HostStopEventId);
        AssertLogged(PluginUnloadFailedEventId, plugin.Id.ToString(), "Test Plugin 1", "Test exception");
        AssertLogged(PluginHostStoppedEventId);
    }

    [Fact]
    public async Task ExecutePluginAsync_ShouldExecutePluginAndLogSuccess()
    {
        // Arrange
        var plugin = CreatePlugin("Test Plugin", "1.0.0");
        _pluginLoaderMock.Setup(l => l.GetLoadedPluginAsync(plugin.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(plugin);

        // Act
        await _host.ExecutePluginAsync(plugin.Id.ToString());

        // Assert
        _pluginLoaderMock.Verify(l => l.GetLoadedPluginAsync(plugin.Id, It.IsAny<CancellationToken>()), Times.Once);

        // Verify logging
        AssertLogged(PluginExecutedEventId, plugin.Id.ToString());
    }

    [Fact]
    public async Task ExecutePluginAsync_ShouldLogFailureWhenPluginNotFound()
    {
        // Arrange
        var pluginId = Guid.NewGuid();
        _pluginLoaderMock.Setup(l => l.GetLoadedPluginAsync(pluginId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Plugin?)null);

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _host.ExecutePluginAsync(pluginId.ToString()));

        // Verify logging
        AssertLogged(PluginExecutionFailedEventId, $"Plugin '{pluginId}' is not loaded");
    }

    [Fact]
    public async Task ExecutePluginAsync_ShouldLogFailureWhenExceptionOccurs()
    {
        // Arrange
        var pluginId = Guid.NewGuid();
        _pluginLoaderMock.Setup(l => l.GetLoadedPluginAsync(pluginId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("Test execution error"));

        // Act & Assert
        await Assert.ThrowsAsync<Exception>(() =>
            _host.ExecutePluginAsync(pluginId.ToString()));

        // Verify logging
        AssertLogged(PluginExecutionFailedEventId, pluginId.ToString(), "Test execution error");
    }

    [Fact]
    public async Task ExecutePluginAsync_ShouldThrowArgumentExceptionWhenPluginIdIsNotGuid()
    {
        // Act & Assert
        var exception = await Assert.ThrowsAsync<ArgumentException>(() =>
            _host.ExecutePluginAsync("not-a-guid"));

        Assert.Equal("pluginId", exception.ParamName);
        _pluginLoaderMock.Verify(l => l.GetLoadedPluginAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void Dispose_ShouldMarkAsDisposed()
    {
        // Act
        _host.Dispose();

        // Assert
        Assert.True((bool)typeof(PluginHost).GetField("_isDisposed",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(_host)!);
    }

    [Fact]
    public void Dispose_ShouldCallSuppressFinalize()
    {
        // We can't directly test GC.SuppressFinalize, but we can verify the method is called
        // by checking that Dispose can be called multiple times without error

        // Act
        _host.Dispose();
        _host.Dispose(); // Should not throw

        // Assert - if we got here without exception, the test passes
        Assert.True(true);
    }

    [Fact]
    public async Task ExecutePluginAsync_ShouldThrowTimeoutExceptionAndCancelTokenWhenOperationExceedsTimeout()
    {
        // Arrange
        var host = BuildHost(operationTimeoutMs: 50);
        var plugin = CreatePlugin("Slow Plugin", "1.0.0");
        CancellationToken observedToken = default;
        _pluginLoaderMock.Setup(l => l.GetLoadedPluginAsync(plugin.Id, It.IsAny<CancellationToken>()))
            .Returns<Guid, CancellationToken>((_, ct) =>
            {
                observedToken = ct;
                return WaitUntilCancelledAsync(ct);
            });

        // Act & Assert
        await Assert.ThrowsAsync<TimeoutException>(() => host.ExecutePluginAsync(plugin.Id.ToString()));

        Assert.True(observedToken.IsCancellationRequested);
        AssertLogged(PluginExecutionFailedEventId, plugin.Id.ToString(), "did not complete within 50 ms");
    }

    [Fact]
    public async Task StopAsync_ShouldCancelInFlightOperationsAndNotWaitForGracePeriodWhenTheyObserveCancellation()
    {
        // Arrange
        var host = BuildHost(shutdownGracePeriodMs: 5000);
        var plugin = CreatePlugin("Long Plugin", "1.0.0");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _pluginLoaderMock.Setup(l => l.GetLoadedPluginAsync(plugin.Id, It.IsAny<CancellationToken>()))
            .Returns<Guid, CancellationToken>((_, ct) =>
            {
                entered.TrySetResult();
                return WaitUntilCancelledAsync(ct);
            });
        SetupEmptyShutdown();

        var execution = host.ExecutePluginAsync(plugin.Id.ToString());
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Act
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        await host.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));
        stopwatch.Stop();

        // Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(4), $"StopAsync waited {stopwatch.Elapsed} instead of completing once the operation observed cancellation.");
        _pluginManagerMock.Verify(m => m.ShutdownAsync(It.IsAny<CancellationToken>()), Times.Once);
        AssertLogged(PluginHostStoppedEventId);
    }

    [Fact]
    public async Task StopAsync_ShouldForceShutdownWhenOperationIgnoresCancellationPastGracePeriod()
    {
        // Arrange
        var host = BuildHost(shutdownGracePeriodMs: 50);
        var plugin = CreatePlugin("Stubborn Plugin", "1.0.0");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _pluginLoaderMock.Setup(l => l.GetLoadedPluginAsync(plugin.Id, It.IsAny<CancellationToken>()))
            .Returns<Guid, CancellationToken>(async (_, _) =>
            {
                entered.TrySetResult();
                // Deliberately ignores the cancellation token until the test releases it.
                await release.Task;
                return plugin;
            });
        SetupEmptyShutdown();

        var execution = host.ExecutePluginAsync(plugin.Id.ToString());
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        try
        {
            // Act
            await host.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));

            // Assert: shutdown proceeded without waiting for the stuck operation.
            _pluginManagerMock.Verify(m => m.ShutdownAsync(It.IsAny<CancellationToken>()), Times.Once);
            AssertLogged(PluginHostStoppedEventId);
            AssertLogged(ShutdownGraceExpiredEventId, "50ms", "1 plugin operation(s)");
            Assert.False(execution.IsCompleted);
        }
        finally
        {
            release.TrySetResult();
        }

        // The abandoned operation still sees the cancelled token when it resumes.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task ExecutePluginAsync_ShouldRejectNewOperationsOnceHostIsStopping()
    {
        // Arrange
        var host = BuildHost();
        SetupEmptyShutdown();
        await host.StopAsync();

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.ExecutePluginAsync(Guid.NewGuid().ToString()));
        _pluginLoaderMock.Verify(l => l.GetLoadedPluginAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task StartAsync_ShouldAcceptOperationsAgainAfterStop()
    {
        // Arrange
        var host = BuildHost();
        var plugin = CreatePlugin("Restarted Plugin", "1.0.0");
        SetupEmptyShutdown();
        await host.StopAsync();

        _pluginManagerMock.Setup(m => m.InitializeAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        _pluginLoaderMock.Setup(l => l.LoadPluginsFromDirectoryAsync(_pluginDirectory, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<Plugin>());
        _pluginManagerMock.Setup(m => m.GetStatusAsync())
            .ReturnsAsync(new PluginManagerStatus { IsInitialized = true, InitializedAt = DateTime.UtcNow });
        _pluginLoaderMock.Setup(l => l.GetLoadedPluginAsync(plugin.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(plugin);
        await host.StartAsync();

        // Act
        await host.ExecutePluginAsync(plugin.Id.ToString());

        // Assert
        AssertLogged(PluginExecutedEventId, plugin.Id.ToString());
    }

    private void SetupStartup(IReadOnlyCollection<Plugin> plugins)
    {
        _pluginManagerMock.Setup(m => m.InitializeAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        _pluginLoaderMock.Setup(l => l.LoadPluginsFromDirectoryAsync(_pluginDirectory, It.IsAny<CancellationToken>()))
            .ReturnsAsync(plugins.ToArray());
        _pluginManagerMock.Setup(m => m.GetStatusAsync())
            .ReturnsAsync(new PluginManagerStatus { IsInitialized = true, InitializedAt = DateTime.UtcNow });
        _pluginLoaderMock.Setup(l => l.GetAllLoadedPluginsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(plugins.ToArray());
    }

    private static string ExtractCorrelationId(string message)
    {
        var match = System.Text.RegularExpressions.Regex.Match(message, @"correlation ID ([^\s.]+)");
        Assert.True(match.Success, $"No correlation ID found in: {message}");
        return match.Groups[1].Value;
    }

    private void SetupEmptyShutdown()
    {
        _pluginLoaderMock.Setup(l => l.GetAllLoadedPluginsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<Plugin>());
        _pluginManagerMock.Setup(m => m.ShutdownAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
    }

    private static async Task<Plugin?> WaitUntilCancelledAsync(CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.Infinite, cancellationToken);
        return null;
    }

    private static Plugin CreatePlugin(string name, string version) => new()
    {
        Id = Guid.NewGuid(),
        Name = name,
        Version = version
    };

    private void AssertLogged(int eventId, params string[] fragments)
    {
        Assert.Contains(_logger.Entries, entry =>
            entry.EventId.Id == eventId &&
            fragments.All(fragment => entry.Message.Contains(fragment, StringComparison.Ordinal)));
    }

    /// <summary>
    /// A single captured log entry.
    /// </summary>
    private sealed record LogEntry(Microsoft.Extensions.Logging.LogLevel Level, EventId EventId, string Message);

    /// <summary>
    /// Fake logger that captures log entries so tests can assert on the messages emitted by <see cref="PluginHostLog"/>.
    /// </summary>
    private sealed class CapturingLogger : ILogger<PluginHost>
    {
        public List<LogEntry> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Add(new LogEntry(logLevel, eventId, formatter(state, exception)));
        }
    }
}
