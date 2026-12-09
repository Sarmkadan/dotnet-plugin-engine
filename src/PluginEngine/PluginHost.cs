#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Diagnostics;
using Microsoft.Extensions.Logging;
using PluginEngine.Configuration;
using PluginEngine.Services.Abstractions;

namespace PluginEngine;

/// <summary>
/// Host for managing the plugin engine lifecycle with detailed logging.
/// </summary>
/// <remarks>
/// Plugin operations run under a token linked from three sources: the caller's token, the host's
/// shutdown token, and a per-call timeout taken from <see cref="PluginEngineOptions.OperationTimeoutMs"/>.
/// <see cref="StopAsync"/> rejects new operations, cancels the shutdown token so in-flight operations
/// can wind down, waits up to <see cref="PluginEngineOptions.ShutdownGracePeriodMs"/> for them to finish,
/// and then forces shutdown regardless of any operation that is still running.
/// </remarks>
public sealed class PluginHost : IPluginHost, IDisposable
{
    private static readonly TimeSpan DrainPollInterval = TimeSpan.FromMilliseconds(10);

    private readonly ILogger<PluginHost> _logger;
    private readonly PluginEngine _engine;
    private readonly object _lifecycleGate = new();
    private CancellationTokenSource _shutdownCts = new();
    private volatile bool _isStopping;
    private int _inFlightCount;
    private bool _isDisposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="PluginHost"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="engine">The plugin engine.</param>
    public PluginHost(ILogger<PluginHost> logger, PluginEngine engine)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(engine);

        _logger = logger;
        _engine = engine;
    }

    /// <summary>
    /// Starts the plugin host and initializes the engine.
    /// </summary>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(PluginHost));
        }

        lock (_lifecycleGate)
        {
            // A previous StopAsync cancelled the shutdown token; start again with a fresh one.
            if (_shutdownCts.IsCancellationRequested)
            {
                _shutdownCts = new CancellationTokenSource();
            }

            _isStopping = false;
        }

        PluginHostLog.HostStart(_logger);
        await _engine.InitializeAsync(cancellationToken);

        // Plugins are loaded in one batch, so the load duration is shared by every plugin it started.
        var loadStopwatch = Stopwatch.StartNew();
        var loadedCount = await _engine.LoadAllPluginsAsync(cancellationToken);
        loadStopwatch.Stop();

        var status = await _engine.GetStatusAsync();
        var plugins = (await _engine.PluginLoader.GetAllLoadedPluginsAsync(cancellationToken)).ToList();

        foreach (var plugin in plugins)
        {
            PluginHostLog.PluginStarted(_logger, plugin.Id.ToString(), plugin.Name, plugin.Version?.ToString(), loadStopwatch.ElapsedMilliseconds);
        }

        var loadedSummary = plugins.Count == 0
            ? "none"
            : string.Join(", ", plugins.Select(p => $"{p.Name} {p.Version}"));
        PluginHostLog.PluginHostStarted(_logger, loadedCount, loadedSummary, status.InitializedAt);
    }

    /// <summary>
    /// Stops the plugin host and shuts down the engine.
    /// </summary>
    /// <remarks>
    /// New plugin operations are rejected immediately. In-flight operations are cancelled and given
    /// <see cref="PluginEngineOptions.ShutdownGracePeriodMs"/> to finish; after that the host unloads
    /// plugins and shuts down the engine even if some operations are still running.
    /// </remarks>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(PluginHost));
        }

        PluginHostLog.HostStop(_logger);

        lock (_lifecycleGate)
        {
            _isStopping = true;
            _shutdownCts.Cancel();
        }

        var gracePeriodMs = _engine.Options.ShutdownGracePeriodMs;
        var drained = await WaitForInFlightOperationsAsync(TimeSpan.FromMilliseconds(gracePeriodMs), cancellationToken);
        if (!drained)
        {
            // Grace period expired: force shutdown and let any remaining operations be abandoned.
            PluginHostLog.ShutdownGraceExpired(_logger, Volatile.Read(ref _inFlightCount), gracePeriodMs);
        }

        var plugins = await _engine.PluginLoader.GetAllLoadedPluginsAsync(cancellationToken);

        foreach (var plugin in plugins)
        {
            var stopwatch = Stopwatch.StartNew();
            try
            {
                await _engine.PluginLoader.UnloadPluginAsync(plugin.Id, cancellationToken);
                stopwatch.Stop();
                PluginHostLog.PluginUnloaded(_logger, plugin.Id.ToString(), plugin.Name, stopwatch.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                stopwatch.Stop();
                PluginHostLog.PluginUnloadFailed(_logger, plugin.Id.ToString(), plugin.Name, stopwatch.ElapsedMilliseconds, ex.ToString());
            }
        }

        await _engine.ShutdownAsync(cancellationToken);
        PluginHostLog.PluginHostStopped(_logger);
    }

    /// <summary>
    /// Executes a plugin by its ID.
    /// </summary>
    /// <remarks>
    /// The operation is cancelled when the caller's token is cancelled, when the host is stopped
    /// (throws <see cref="OperationCanceledException"/>), or when <see cref="PluginEngineOptions.OperationTimeoutMs"/>
    /// elapses (throws <see cref="TimeoutException"/>).
    /// </remarks>
    /// <param name="pluginId">The plugin ID.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    /// <exception cref="InvalidOperationException">The plugin is not loaded, or the host is stopping.</exception>
    /// <exception cref="TimeoutException">The operation exceeded the configured timeout.</exception>
    public async Task ExecutePluginAsync(string pluginId, CancellationToken cancellationToken = default)
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(PluginHost));
        }

        if (string.IsNullOrWhiteSpace(pluginId))
        {
            throw new ArgumentException("Plugin ID cannot be null or empty.", nameof(pluginId));
        }

        if (!Guid.TryParse(pluginId, out var parsedPluginId))
        {
            throw new ArgumentException("Plugin ID must be a valid GUID.", nameof(pluginId));
        }

        var correlationId = Guid.NewGuid().ToString();

        // Register the operation before checking _isStopping so StopAsync cannot miss it.
        Interlocked.Increment(ref _inFlightCount);
        try
        {
            if (_isStopping)
            {
                const string rejectionMessage = "Plugin host is stopping; new plugin operations are rejected.";
                PluginHostLog.PluginExecutionFailed(_logger, pluginId, correlationId, rejectionMessage);
                throw new InvalidOperationException(rejectionMessage);
            }

            await ExecuteCoreAsync(pluginId, parsedPluginId, correlationId, cancellationToken);
        }
        finally
        {
            Interlocked.Decrement(ref _inFlightCount);
        }
    }

    /// <summary>
    /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
    /// </summary>
    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        // Note: We don't dispose the engine here as it might be shared
        GC.SuppressFinalize(this);
    }

    private async Task ExecuteCoreAsync(string pluginId, Guid parsedPluginId, string correlationId, CancellationToken cancellationToken)
    {
        CancellationToken shutdownToken;
        lock (_lifecycleGate)
        {
            shutdownToken = _shutdownCts.Token;
        }

        var timeoutMs = _engine.Options.OperationTimeoutMs;
        using var timeoutCts = new CancellationTokenSource(timeoutMs > 0 ? timeoutMs : Timeout.Infinite);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, shutdownToken, timeoutCts.Token);

        try
        {
            var plugin = await _engine.PluginLoader.GetLoadedPluginAsync(parsedPluginId, linkedCts.Token);
            if (plugin == null)
            {
                throw new InvalidOperationException($"Plugin '{pluginId}' is not loaded.");
            }

            await InvokePluginAsync(plugin, linkedCts.Token);
            PluginHostLog.PluginExecuted(_logger, pluginId, correlationId);
        }
        catch (OperationCanceledException oce) when (IsTimeoutOnly(timeoutCts, shutdownToken, cancellationToken))
        {
            var timeoutException = new TimeoutException(
                $"Plugin '{pluginId}' did not complete within {timeoutMs} ms.", oce);
            PluginHostLog.PluginExecutionFailed(_logger, pluginId, correlationId, timeoutException.ToString());
            throw timeoutException;
        }
        catch (Exception ex)
        {
            PluginHostLog.PluginExecutionFailed(_logger, pluginId, correlationId, ex.ToString());
            throw;
        }
    }

    /// <summary>
    /// Runs the plugin's entry point. This is the single place where plugin code is invoked;
    /// it must honour <paramref name="cancellationToken"/>.
    /// </summary>
    /// <remarks>
    /// Placeholder: the plugin entry point is not yet defined, so this only checks cancellation.
    /// </remarks>
    private static Task InvokePluginAsync(Domain.Entities.Plugin plugin, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    private static bool IsTimeoutOnly(
        CancellationTokenSource timeoutCts,
        CancellationToken shutdownToken,
        CancellationToken callerToken)
    {
        return timeoutCts.IsCancellationRequested && !shutdownToken.IsCancellationRequested && !callerToken.IsCancellationRequested;
    }

    private async Task<bool> WaitForInFlightOperationsAsync(TimeSpan gracePeriod, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        while (Volatile.Read(ref _inFlightCount) > 0)
        {
            if (stopwatch.Elapsed >= gracePeriod)
            {
                return false;
            }

            await Task.Delay(DrainPollInterval, cancellationToken);
        }

        return true;
    }
}

// Logger messages for PluginHost
internal static partial class PluginHostLog
{
    [LoggerMessage(EventId = 1000, Level = Microsoft.Extensions.Logging.LogLevel.Information, Message = "Plugin host started at {StartedAt:O}. Loaded {LoadedCount} plugin(s): {LoadedPlugins}.")]
    public static partial void PluginHostStarted(ILogger logger, int loadedCount, string loadedPlugins, DateTimeOffset startedAt);

    [LoggerMessage(EventId = 1001, Level = Microsoft.Extensions.Logging.LogLevel.Information, Message = "Plugin host stopped.")]
    public static partial void PluginHostStopped(ILogger logger);

    [LoggerMessage(EventId = 1002, Level = Microsoft.Extensions.Logging.LogLevel.Information, Message = "Plugin started: {PluginId} ({PluginName}) version {PluginVersion} in {ElapsedMilliseconds}ms (batch load).")]
    public static partial void PluginStarted(ILogger logger, string pluginId, string pluginName, string? pluginVersion, long elapsedMilliseconds);

    [LoggerMessage(EventId = 1003, Level = Microsoft.Extensions.Logging.LogLevel.Information, Message = "Plugin unloaded: {PluginId} ({PluginName}) in {ElapsedMilliseconds}ms.")]
    public static partial void PluginUnloaded(ILogger logger, string pluginId, string pluginName, long elapsedMilliseconds);

    [LoggerMessage(EventId = 1004, Level = Microsoft.Extensions.Logging.LogLevel.Error, Message = "Failed to unload plugin: {PluginId} ({PluginName}) after {ElapsedMilliseconds}ms. Error: {ErrorMessage}")]
    public static partial void PluginUnloadFailed(ILogger logger, string pluginId, string pluginName, long elapsedMilliseconds, string errorMessage);

    [LoggerMessage(EventId = 1005, Level = Microsoft.Extensions.Logging.LogLevel.Information, Message = "Plugin executed: {PluginId} with correlation ID {CorrelationId}.")]
    public static partial void PluginExecuted(ILogger logger, string pluginId, string correlationId);

    [LoggerMessage(EventId = 1006, Level = Microsoft.Extensions.Logging.LogLevel.Error, Message = "Plugin execution failed: {PluginId} with correlation ID {CorrelationId}. Error: {ErrorMessage}")]
    public static partial void PluginExecutionFailed(ILogger logger, string pluginId, string correlationId, string errorMessage);

    [LoggerMessage(EventId = 1007, Level = Microsoft.Extensions.Logging.LogLevel.Debug, Message = "Starting plugin host...")]
    public static partial void HostStart(ILogger logger);

    [LoggerMessage(EventId = 1008, Level = Microsoft.Extensions.Logging.LogLevel.Debug, Message = "Stopping plugin host...")]
    public static partial void HostStop(ILogger logger);

    [LoggerMessage(EventId = 1009, Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "Shutdown grace period of {GracePeriodMs}ms expired with {InFlightCount} plugin operation(s) still running; forcing shutdown.")]
    public static partial void ShutdownGraceExpired(ILogger logger, int inFlightCount, long gracePeriodMs);
}
