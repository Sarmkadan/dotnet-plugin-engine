#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;

namespace PluginEngine.Services.Implementations;

/// <summary>
/// Handles low-level assembly loading into isolated <see cref="AssemblyLoadContext"/> instances,
/// providing assembly resolution and safe unloading with collectibility support.
/// </summary>
public sealed partial class PluginLoader : IDisposable
{
    private const int MaxLeakCheckCollectionPasses = 3;

    private readonly ILogger<PluginLoader> _logger;
    private readonly IOptions<PluginEngineOptions> _options;
    private readonly ConcurrentDictionary<Guid, AssemblyLoadContext> _loadContexts = new();
    private readonly ConcurrentDictionary<Guid, Assembly> _loadedAssemblies = new();
    private readonly ConcurrentDictionary<Guid, Func<AssemblyLoadContext, AssemblyName, Assembly?>> _resolvingHandlers = new();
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

        using var scope = BeginPluginScope(pluginId);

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
        LogContextCreated(_logger, pluginId, context.Name ?? string.Empty);
        Func<AssemblyLoadContext, AssemblyName, Assembly?> handler = (_, name) => OnAssemblyResolving(pluginId, name);
        context.Resolving += handler;
        _resolvingHandlers[pluginId] = handler;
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
            context.Resolving -= handler;
            _resolvingHandlers.TryRemove(pluginId, out _);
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

        using var scope = BeginPluginScope(pluginId);
        var startedAt = Stopwatch.GetTimestamp();

        if (!TryUnloadContext(pluginId, out var contextRef, out var contextName))
        {
            LogNoLoadContext(_logger, pluginId);
            return false;
        }

        DetectContextLeak(pluginId, contextName, contextRef);
        LogContextUnloaded(_logger, pluginId, contextName, Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
        return true;
    }

    /// <summary>
    /// Removes the context for <paramref name="pluginId"/>, requests its unload, and returns a weak
    /// reference used for leak detection. Kept separate so that no strong reference to the context
    /// survives in the caller's frame when the collection passes run.
    /// </summary>
    private bool TryUnloadContext(Guid pluginId, out WeakReference<AssemblyLoadContext>? contextRef, out string contextName)
    {
        if (!_loadContexts.TryRemove(pluginId, out var context))
        {
            contextRef = null;
            contextName = string.Empty;
            return false;
        }

        _loadedAssemblies.TryRemove(pluginId, out _);
        contextName = context.Name ?? string.Empty;
        LogUnloadInitiated(_logger, pluginId, contextName);
        // Remove the Resolving event handler to allow the context to be collected
        if (_resolvingHandlers.TryRemove(pluginId, out var handler))
        {
            context.Resolving -= handler;
        }
        context.Unload();
        contextRef = new WeakReference<AssemblyLoadContext>(context);
        return true;
    }

    /// <summary>
    /// Forces up to <see cref="MaxLeakCheckCollectionPasses"/> garbage collections and logs whether the unloaded
    /// context was reclaimed. A context that survives is logged as a suspected leak; this usually means something
    /// still holds a strong reference to a type or assembly from the plugin.
    /// </summary>
    private void DetectContextLeak(Guid pluginId, string contextName, WeakReference<AssemblyLoadContext>? contextRef)
    {
        if (contextRef is null)
        {
            return;
        }

        for (var pass = 1; pass <= MaxLeakCheckCollectionPasses; pass++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();

            if (!contextRef.TryGetTarget(out _))
            {
                LogContextReleased(_logger, pluginId, contextName, pass);
                return;
            }
        }

        LogContextLeakSuspected(_logger, pluginId, contextName, MaxLeakCheckCollectionPasses);
    }

    /// <summary>
    /// Handles an assembly request that the plugin's load context could not satisfy itself.
    /// The context never supplies assemblies, so this always reports a miss.
    /// </summary>
    private Assembly? OnAssemblyResolving(Guid pluginId, AssemblyName name)
    {
        using var scope = BeginPluginScope(pluginId);
        LogAssemblyResolutionMiss(_logger, pluginId, name.FullName);
        return null;
    }

    private IDisposable? BeginPluginScope(Guid pluginId) =>
        _logger.BeginScope(new Dictionary<string, object> { ["PluginId"] = pluginId });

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
            using var scope = BeginPluginScope(id);
            var startedAt = Stopwatch.GetTimestamp();
            try
            {
                LogUnloadInitiated(_logger, id, context.Name ?? string.Empty);
                context.Unload();
                LogContextUnloaded(_logger, id, context.Name ?? string.Empty, Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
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
        Message = "Unload completed for plugin {PluginId} (context {ContextName}) in {DurationMs} ms.")]
    private static partial void LogContextUnloaded(ILogger logger, Guid pluginId, string contextName, double durationMs);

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

    [LoggerMessage(EventId = 10, Level = Microsoft.Extensions.Logging.LogLevel.Debug,
        Message = "Created collectible load context {ContextName} for plugin {PluginId}.")]
    private static partial void LogContextCreated(ILogger logger, Guid pluginId, string contextName);

    [LoggerMessage(EventId = 11, Level = Microsoft.Extensions.Logging.LogLevel.Debug,
        Message = "Assembly resolution miss for {AssemblyName} in load context of plugin {PluginId}; no resolver supplied it.")]
    private static partial void LogAssemblyResolutionMiss(ILogger logger, Guid pluginId, string assemblyName);

    [LoggerMessage(EventId = 12, Level = Microsoft.Extensions.Logging.LogLevel.Information,
        Message = "Unload initiated for plugin {PluginId} (context {ContextName}).")]
    private static partial void LogUnloadInitiated(ILogger logger, Guid pluginId, string contextName);

    [LoggerMessage(EventId = 13, Level = Microsoft.Extensions.Logging.LogLevel.Information,
        Message = "Leak check passed: context {ContextName} for plugin {PluginId} was released after {Passes} collection pass(es).")]
    private static partial void LogContextReleased(ILogger logger, Guid pluginId, string contextName, int passes);

    [LoggerMessage(EventId = 14, Level = Microsoft.Extensions.Logging.LogLevel.Warning,
        Message = "Possible leak: context {ContextName} for plugin {PluginId} is still alive after {Passes} collection pass(es).")]
    private static partial void LogContextLeakSuspected(ILogger logger, Guid pluginId, string contextName, int passes);
}
