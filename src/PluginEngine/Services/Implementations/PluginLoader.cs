#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Diagnostics;
using System.Runtime.Loader;

namespace PluginEngine.Services.Implementations;

/// <summary>
/// Handles low-level assembly loading into isolated <see cref="AssemblyLoadContext"/> instances,
/// providing assembly resolution and safe unloading with collectibility support.
/// </summary>
public sealed partial class PluginLoader : IDisposable
{
    private readonly ILogger<PluginLoader> _logger;
    private readonly IOptions<PluginEngineOptions> _options;
    private readonly ConcurrentDictionary<Guid, AssemblyLoadContext> _loadContexts = new();
    private readonly ConcurrentDictionary<Guid, Assembly> _loadedAssemblies = new();
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="PluginLoader"/> class.
    /// </summary>
    /// <param name="logger">Logger for diagnostic output.</param>
    /// <param name="options">Plugin engine configuration options.</param>
    public PluginLoader(ILogger<PluginLoader> logger, IOptions<PluginEngineOptions> options)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(options);
        _logger = logger;
        _options = options;
    }

    /// <summary>
    /// Loads an assembly from <paramref name="assemblyPath"/> into a new collectible
    /// <see cref="AssemblyLoadContext"/> and returns the primary assembly.
    /// </summary>
    /// <param name="pluginId">Unique identifier to associate with this load context.</param>
    /// <param name="assemblyPath">Absolute path to the plugin assembly DLL.</param>
    /// <returns>The loaded <see cref="Assembly"/>.</returns>
    /// <exception cref="PluginLoadException">Thrown when the assembly cannot be loaded.</exception>
    public Assembly LoadAssembly(Guid pluginId, string assemblyPath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyPath);

        if (_loadContexts.ContainsKey(pluginId))
        {
            LogPluginAlreadyLoaded(_logger, pluginId);
            throw new PluginLoadException($"Plugin {pluginId} is already loaded.");
        }

        var fullPath = Path.GetFullPath(assemblyPath);
        if (!File.Exists(fullPath))
        {
            throw new PluginLoadException($"Assembly not found: {fullPath}");
        }

        var startedAt = Stopwatch.GetTimestamp();
        var context = new AssemblyLoadContext($"Plugin-{pluginId}", isCollectible: true);
        try
        {
            var assembly = context.LoadFromAssemblyPath(fullPath);
            _loadContexts[pluginId] = context;
            _loadedAssemblies[pluginId] = assembly;

            LogPluginLoaded(
                _logger,
                pluginId,
                assembly.GetName().Version,
                fullPath,
                Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
            return assembly;
        }
        catch (Exception ex) when (ex is not PluginLoadException)
        {
            context.Unload();
            LogPluginLoadFailed(
                _logger,
                pluginId,
                fullPath,
                Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds,
                ex);
            throw new PluginLoadException($"Failed to load assembly from {fullPath}.", ex);
        }
    }

    /// <summary>
    /// Unloads the <see cref="AssemblyLoadContext"/> associated with the given plugin,
    /// allowing the runtime to collect the assemblies when no references remain.
    /// </summary>
    /// <param name="pluginId">The plugin whose load context should be unloaded.</param>
    /// <returns><c>true</c> if the context was found and unloaded; otherwise <c>false</c>.</returns>
    public bool UnloadAssembly(Guid pluginId)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!_loadContexts.TryRemove(pluginId, out var context))
        {
            LogNoLoadContext(_logger, pluginId);
            return false;
        }

        _loadedAssemblies.TryRemove(pluginId, out _);
        context.Unload();
        LogContextUnloaded(_logger, pluginId);
        return true;
    }

    /// <summary>
    /// Returns the assembly loaded for <paramref name="pluginId"/>, or <c>null</c> if none is loaded.
    /// </summary>
    /// <param name="pluginId">The plugin identifier.</param>
    /// <returns>The <see cref="Assembly"/> if loaded; otherwise <c>null</c>.</returns>
    public Assembly? GetLoadedAssembly(Guid pluginId)
    {
        _loadedAssemblies.TryGetValue(pluginId, out var assembly);
        return assembly;
    }

    /// <summary>
    /// Scans a directory for <c>*.dll</c> files and returns their paths as potential plugin assemblies.
    /// Does not load them.
    /// </summary>
    /// <param name="directoryPath">The directory to scan.</param>
    /// <returns>An array of absolute paths to DLL files found.</returns>
    public string[] DiscoverAssemblies(string directoryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);

        var dir = Path.GetFullPath(directoryPath);
        LogDiscoveryStarted(_logger, dir);

        var startedAt = Stopwatch.GetTimestamp();
        if (!Directory.Exists(dir))
        {
            LogDirectoryMissing(_logger, dir);
            LogDiscoveryFinished(_logger, dir, 0, Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
            return [];
        }

        var files = Directory.GetFiles(dir, "*.dll", SearchOption.AllDirectories);
        LogDiscoveryFinished(_logger, dir, files.Length, Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
        return files;
    }

    /// <summary>
    /// Returns the number of currently active load contexts.
    /// </summary>
    public int ActiveContextCount => _loadContexts.Count;

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        foreach (var (id, context) in _loadContexts)
        {
            try
            {
                context.Unload();
            }
            catch (Exception ex)
            {
                LogUnloadDuringDisposeFailed(_logger, id, ex);
            }
        }

        _loadContexts.Clear();
        _loadedAssemblies.Clear();
    }

    [LoggerMessage(EventId = 1, Level = Microsoft.Extensions.Logging.LogLevel.Warning,
        Message = "Plugin {PluginId} already has a load context; unload it first.")]
    private static partial void LogPluginAlreadyLoaded(ILogger logger, Guid pluginId);

    [LoggerMessage(EventId = 2, Level = Microsoft.Extensions.Logging.LogLevel.Information,
        Message = "Plugin {PluginId} version {Version} loaded from {Path} in {DurationMs} ms.")]
    private static partial void LogPluginLoaded(ILogger logger, Guid pluginId, Version? version, string path, double durationMs);

    [LoggerMessage(EventId = 3, Level = Microsoft.Extensions.Logging.LogLevel.Error,
        Message = "Failed to load plugin {PluginId} from {Path} after {DurationMs} ms.")]
    private static partial void LogPluginLoadFailed(ILogger logger, Guid pluginId, string path, double durationMs, Exception exception);

    [LoggerMessage(EventId = 4, Level = Microsoft.Extensions.Logging.LogLevel.Warning,
        Message = "No load context found for plugin {PluginId}.")]
    private static partial void LogNoLoadContext(ILogger logger, Guid pluginId);

    [LoggerMessage(EventId = 5, Level = Microsoft.Extensions.Logging.LogLevel.Information,
        Message = "Unloaded context for plugin {PluginId}.")]
    private static partial void LogContextUnloaded(ILogger logger, Guid pluginId);

    [LoggerMessage(EventId = 6, Level = Microsoft.Extensions.Logging.LogLevel.Information,
        Message = "Plugin discovery started in {Dir}.")]
    private static partial void LogDiscoveryStarted(ILogger logger, string dir);

    [LoggerMessage(EventId = 7, Level = Microsoft.Extensions.Logging.LogLevel.Information,
        Message = "Plugin discovery finished in {Dir}: {Count} assemblies found in {DurationMs} ms.")]
    private static partial void LogDiscoveryFinished(ILogger logger, string dir, int count, double durationMs);

    [LoggerMessage(EventId = 8, Level = Microsoft.Extensions.Logging.LogLevel.Warning,
        Message = "Plugin directory does not exist: {Dir}.")]
    private static partial void LogDirectoryMissing(ILogger logger, string dir);

    [LoggerMessage(EventId = 9, Level = Microsoft.Extensions.Logging.LogLevel.Error,
        Message = "Error unloading context for plugin {PluginId} during dispose.")]
    private static partial void LogUnloadDuringDisposeFailed(ILogger logger, Guid pluginId, Exception exception);
}
