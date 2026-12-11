#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.Options;
using PluginEngine.Configuration;
using PluginEngine.Domain.Entities;
using PluginEngine.Services.Abstractions;

namespace PluginEngine.Services.Implementations;

/// <summary>
/// Service implementation for managing hot reload of plugins.
/// </summary>
public sealed class HotReloadService : IHotReloadService
{
    /// <summary>
    /// The maximum number of recent hot reload events to retain.
    /// </summary>
    private const int MaxRecentEvents = 100;

    /// <summary>
    /// The number of recent hot reload events to include in statistics.
    /// </summary>
    private const int RecentEventsInStatistics = 10;

    /// <summary>
    /// Path comparison used to match a changed file against a plugin's assembly path.
    /// </summary>
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly IPluginLoaderService _pluginLoaderService;
    private readonly IOptions<PluginEngineOptions> _options;
    private readonly ConcurrentDictionary<Guid, Func<Plugin, Task>> _hotReloadCallbacks = new();
    private readonly ConcurrentDictionary<Guid, HotReloadStatus> _hotReloadStatusMap = new();
    private readonly List<HotReloadEvent> _recentEvents = new();
    private readonly object _recentEventsLock = new();
    private readonly object _pendingChangesLock = new();
    private readonly Dictionary<string, CancellationTokenSource> _pendingChanges =
        new(PathComparison == StringComparison.OrdinalIgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private CancellationTokenSource? _monitoringTokenSource;
    private FileSystemWatcher? _fileSystemWatcher;
    private ChannelWriter<string>? _reloadWriter;
    private Task? _monitoringTask;
    private string _monitoringDirectory = string.Empty;

    /// <summary>Initializes a new instance of the <see cref="HotReloadService"/> class.</summary>
    public HotReloadService(IPluginLoaderService pluginLoaderService)
        : this(pluginLoaderService, Options.Create(new PluginEngineOptions()))
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="HotReloadService"/> class that watches
    /// <see cref="PluginEngineOptions.PluginDirectory"/>.
    /// </summary>
    /// <param name="pluginLoaderService">The service used to look up and reload loaded plugins.</param>
    /// <param name="options">The options supplying the plugin directory, the enable flag and the quiet period.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="pluginLoaderService"/> or <paramref name="options"/> is <c>null</c>.</exception>
    public HotReloadService(IPluginLoaderService pluginLoaderService, IOptions<PluginEngineOptions> options)
    {
        _pluginLoaderService = pluginLoaderService ?? throw new ArgumentNullException(nameof(pluginLoaderService));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <summary>
    /// Starts monitoring for changes and enables hot reload.
    /// </summary>
    /// <remarks>
    /// Creates <see cref="PluginEngineOptions.PluginDirectory"/> if it does not exist. Watches it,
    /// including subdirectories, for <c>*.dll</c> changes.
    /// </remarks>
    public async Task StartHotReloadMonitoringAsync(CancellationToken cancellationToken = default)
    {
        var newTokenSource = new CancellationTokenSource();
        if (Interlocked.CompareExchange(ref _monitoringTokenSource, newTokenSource, null) != null)
        {
            newTokenSource.Dispose();
            return;
        }

        _monitoringDirectory = Path.GetFullPath(_options.Value.PluginDirectory);
        Directory.CreateDirectory(_monitoringDirectory);

        var reloadChannel = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
        lock (_pendingChangesLock)
        {
            _reloadWriter = reloadChannel.Writer;
        }

        _monitoringTask = ProcessReloadRequestsAsync(reloadChannel.Reader, newTokenSource.Token);

        _fileSystemWatcher = new FileSystemWatcher(_monitoringDirectory, "*.dll")
        {
            IncludeSubdirectories = true
        };

        _fileSystemWatcher.Changed += OnPluginFileChanged;
        _fileSystemWatcher.Created += OnPluginFileChanged;
        _fileSystemWatcher.Renamed += OnPluginFileRenamed;
        _fileSystemWatcher.EnableRaisingEvents = true;

        await Task.CompletedTask;
    }

    /// <summary>
    /// Stops monitoring for changes.
    /// </summary>
    /// <remarks>
    /// Cancels pending debounced changes, completes the reload queue and waits for the reload loop to exit.
    /// Has no effect when monitoring is not running.
    /// </remarks>
    public async Task StopHotReloadMonitoringAsync()
    {
        var tokenSource = _monitoringTokenSource;
        if (tokenSource is null)
        {
            return;
        }

        tokenSource.Cancel();
        _fileSystemWatcher?.Dispose();
        _fileSystemWatcher = null;
        _monitoringTokenSource = null;

        lock (_pendingChangesLock)
        {
            foreach (var pending in _pendingChanges.Values)
            {
                pending.Cancel();
                pending.Dispose();
            }

            _pendingChanges.Clear();
            _reloadWriter?.TryComplete();
            _reloadWriter = null;
        }

        if (_monitoringTask is not null)
        {
            await _monitoringTask;
            _monitoringTask = null;
        }

        tokenSource.Dispose();
    }

    /// <summary>
    /// Checks if a plugin can be hot reloaded.
    /// </summary>
    public bool CanHotReload(Plugin plugin)
    {
        if (plugin is null)
        {
            return false;
        }

        return plugin.SupportsHotReload && plugin.Status == PluginStatus.Loaded;
    }

    /// <summary>
    /// Performs a hot reload of a plugin.
    /// </summary>
    public async Task<bool> HotReloadPluginAsync(Guid pluginId, CancellationToken cancellationToken = default)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var plugin = await _pluginLoaderService.GetLoadedPluginAsync(pluginId, cancellationToken);

        if (plugin is null)
        {
            return false;
        }

        if (!CanHotReload(plugin))
        {
            return false;
        }

        try
        {
            var reloaded = await _pluginLoaderService.ReloadPluginAsync(pluginId, cancellationToken);
            stopwatch.Stop();

            var @event = new HotReloadEvent
            {
                PluginId = pluginId,
                Timestamp = DateTime.UtcNow,
                Success = true,
                Duration = stopwatch.Elapsed
            };

            RecordHotReloadEvent(@event);
            UpdateHotReloadStatus(pluginId, true, null);

            if (_hotReloadCallbacks.TryGetValue(pluginId, out var callback))
            {
                await callback(reloaded);
            }

            return true;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();

            var @event = new HotReloadEvent
            {
                PluginId = pluginId,
                Timestamp = DateTime.UtcNow,
                Success = false,
                ErrorMessage = ex.Message,
                Duration = stopwatch.Elapsed
            };

            RecordHotReloadEvent(@event);
            UpdateHotReloadStatus(pluginId, false, ex.Message);

            return false;
        }
    }

    /// <summary>
    /// Gets hot reload statistics.
    /// </summary>
    public async Task<HotReloadStatistics> GetStatisticsAsync()
    {
        List<HotReloadEvent> snapshot;
        lock (_recentEventsLock)
        {
            snapshot = new List<HotReloadEvent>(_recentEvents);
        }

        var stats = new HotReloadStatistics
        {
            TotalReloads = snapshot.Count,
            SuccessfulReloads = snapshot.Count(e => e.Success),
            FailedReloads = snapshot.Count(e => !e.Success),
            LastReloadTime = snapshot.LastOrDefault()?.Timestamp,
            RecentEvents = new List<HotReloadEvent>(snapshot.TakeLast(RecentEventsInStatistics))
        };

        if (snapshot.Count > 0)
        {
            stats.AverageReloadTime = TimeSpan.FromMilliseconds(snapshot.Average(e => e.Duration.TotalMilliseconds));
        }

        return await Task.FromResult(stats);
    }

    /// <summary>
    /// Registers a hot reload callback.
    /// </summary>
    /// <param name="pluginId">The identifier of the plugin the callback is registered for.</param>
    /// <param name="callback">The callback to invoke after the plugin is hot reloaded. Ignored when <c>null</c>.</param>
    public void RegisterHotReloadCallback(Guid pluginId, Func<Plugin, Task> callback)
    {
        if (callback is not null)
        {
            _hotReloadCallbacks[pluginId] = callback;
        }
    }

    /// <summary>
    /// Unregisters a hot reload callback.
    /// </summary>
    /// <param name="pluginId">The identifier of the plugin whose callback should be removed.</param>
    public void UnregisterHotReloadCallback(Guid pluginId)
    {
        _hotReloadCallbacks.TryRemove(pluginId, out _);
    }

    /// <summary>
    /// Gets the hot reload status of a plugin.
    /// </summary>
    public async Task<HotReloadStatus?> GetHotReloadStatusAsync(Guid pluginId, CancellationToken cancellationToken = default)
    {
        return await Task.FromResult(_hotReloadStatusMap.TryGetValue(pluginId, out var status) ? status : null);
    }

    /// <summary>
    /// Removes callbacks belonging to a specific AssemblyLoadContext to prevent memory leaks.
    /// </summary>
    /// <param name="context">The AssemblyLoadContext whose callbacks should be removed.</param>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is <c>null</c>.</exception>
    public void RemoveCallbacksForContext(System.Runtime.Loader.AssemblyLoadContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        foreach (var key in _hotReloadCallbacks.Keys.ToList())
        {
            if (_hotReloadCallbacks.TryGetValue(key, out var callback))
            {
                var assembly = callback.Method.DeclaringType?.Assembly;
                if (assembly != null && System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(assembly) == context)
                {
                    _hotReloadCallbacks.TryRemove(key, out _);
                }
            }
        }
    }

    private void OnPluginFileChanged(object sender, FileSystemEventArgs e)
    {
        QueueFileChange(e.FullPath);
    }

    private void OnPluginFileRenamed(object sender, RenamedEventArgs e)
    {
        QueueFileChange(e.FullPath);
    }

    /// <summary>
    /// Debounces a change to a file: each new event for the same path restarts the quiet period,
    /// and the path is queued for reload only once no further event arrives within it.
    /// </summary>
    private void QueueFileChange(string path)
    {
        var quietPeriod = TimeSpan.FromMilliseconds(_options.Value.HotReloadCheckIntervalMs);
        var pending = new CancellationTokenSource();

        lock (_pendingChangesLock)
        {
            if (_reloadWriter is null)
            {
                pending.Dispose();
                return;
            }

            if (_pendingChanges.Remove(path, out var previous))
            {
                previous.Cancel();
                previous.Dispose();
            }

            _pendingChanges[path] = pending;
        }

        _ = DispatchAfterQuietPeriodAsync(path, pending, quietPeriod);
    }

    private async Task DispatchAfterQuietPeriodAsync(string path, CancellationTokenSource pending, TimeSpan quietPeriod)
    {
        try
        {
            await Task.Delay(quietPeriod, pending.Token);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer event for this path, or monitoring was stopped.
            return;
        }

        lock (_pendingChangesLock)
        {
            if (!_pendingChanges.TryGetValue(path, out var current) || current != pending)
            {
                return;
            }

            _pendingChanges.Remove(path);
            pending.Dispose();
            _reloadWriter?.TryWrite(path);
        }
    }

    /// <summary>
    /// Drains the queue of settled file changes and reloads the plugins loaded from them.
    /// Runs until the monitoring token is cancelled or the queue is completed.
    /// </summary>
    private async Task ProcessReloadRequestsAsync(ChannelReader<string> reader, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var path in reader.ReadAllAsync(cancellationToken))
            {
                try
                {
                    await ReloadPluginsFromFileAsync(path, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception)
                {
                    // A failed plugin lookup must not end monitoring. Reload failures themselves
                    // are recorded by HotReloadPluginAsync.
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Monitoring was stopped.
        }
    }

    private async Task ReloadPluginsFromFileAsync(string path, CancellationToken cancellationToken)
    {
        if (!_options.Value.EnableHotReload)
        {
            return;
        }

        var plugins = await _pluginLoaderService.GetAllLoadedPluginsAsync(cancellationToken);
        var pluginIds = plugins
            .Where(plugin => IsSameAssemblyPath(plugin.AssemblyPath, path))
            .Select(plugin => plugin.Id)
            .ToList();

        foreach (var pluginId in pluginIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await HotReloadPluginAsync(pluginId, cancellationToken);
        }
    }

    private static bool IsSameAssemblyPath(string assemblyPath, string changedPath)
    {
        if (string.IsNullOrWhiteSpace(assemblyPath))
        {
            return false;
        }

        return string.Equals(Path.GetFullPath(assemblyPath), changedPath, PathComparison);
    }

    private void RecordHotReloadEvent(HotReloadEvent @event)
    {
        lock (_recentEventsLock)
        {
            _recentEvents.Add(@event);
            if (_recentEvents.Count > MaxRecentEvents)
            {
                _recentEvents.RemoveAt(0);
            }
        }
    }

    private void UpdateHotReloadStatus(Guid pluginId, bool success, string? errorMessage)
    {
        _hotReloadStatusMap.AddOrUpdate(pluginId,
            new HotReloadStatus
            {
                PluginId = pluginId,
                SupportsHotReload = true,
                LastReloadTime = DateTime.UtcNow,
                ReloadCount = 1,
                LastError = errorMessage
            },
            (id, existing) =>
            {
                return new HotReloadStatus
                {
                    PluginId = existing.PluginId,
                    SupportsHotReload = existing.SupportsHotReload,
                    LastReloadTime = DateTime.UtcNow,
                    ReloadCount = existing.ReloadCount + 1,
                    LastError = success ? null : errorMessage
                };
            });
    }
}
