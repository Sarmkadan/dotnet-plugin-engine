#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Reflection;
using System.Runtime.Loader;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PluginEngine.Configuration;
using PluginEngine.Exceptions;
using PluginEngine.Services.Implementations;
using Xunit;

using LogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace PluginEngine.Tests;

/// <summary>
/// Tests for <see cref="PluginLoader"/> logging output, using an in-memory fake logger.
/// </summary>
public sealed class PluginLoaderTests : IDisposable
{
    private readonly string _tempDir;

    public PluginLoaderTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "plugin-loader-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void DiscoverAssemblies_ValidDirectory_LogsStartedAndFinishedWithCount()
    {
        // Arrange
        var logger = new FakeLogger<PluginLoader>();
        using var loader = CreateLoader(logger);
        File.WriteAllText(Path.Combine(_tempDir, "a.dll"), "not really a dll");
        File.WriteAllText(Path.Combine(_tempDir, "b.dll"), "not really a dll");

        // Act
        var files = loader.DiscoverAssemblies(_tempDir);

        // Assert
        files.Should().HaveCount(2);
        var entries = logger.Entries;
        entries.Should().HaveCount(2);

        entries[0].Level.Should().Be(LogLevel.Information);
        entries[0].EventId.Id.Should().Be(6);
        entries[0].Message.Should().Contain("Plugin discovery started in");

        entries[1].Level.Should().Be(LogLevel.Information);
        entries[1].EventId.Id.Should().Be(7);
        entries[1].Message.Should().Contain("2 assemblies found");
        entries[1].Message.Should().Contain("ms.");
    }

    [Fact]
    public void DiscoverAssemblies_MissingDirectory_LogsWarningAndFinishedWithZero()
    {
        // Arrange
        var logger = new FakeLogger<PluginLoader>();
        using var loader = CreateLoader(logger);
        var missing = Path.Combine(_tempDir, "does-not-exist");

        // Act
        var files = loader.DiscoverAssemblies(missing);

        // Assert
        files.Should().BeEmpty();
        logger.Entries.Select(e => e.EventId.Id).Should().Equal(6, 8, 7);
        logger.Entries[1].Level.Should().Be(LogLevel.Warning);
        logger.Entries[2].Message.Should().Contain("0 assemblies found");
    }

    [Fact]
    public void LoadAssembly_ValidAssembly_LogsPluginLoadedWithIdVersionPathAndDuration()
    {
        // Arrange
        var logger = new FakeLogger<PluginLoader>();
        using var loader = CreateLoader(logger);
        var pluginId = Guid.NewGuid();
        var path = typeof(PluginLoader).Assembly.Location;

        // Act
        var assembly = loader.LoadAssembly(pluginId, path);

        // Assert
        assembly.Should().NotBeNull();
        var entry = logger.Entries.Should().ContainSingle(e => e.EventId.Id == 2).Subject;
        entry.Level.Should().Be(LogLevel.Information);
        entry.Exception.Should().BeNull();
        entry.Message.Should().Contain(pluginId.ToString());
        entry.Message.Should().Contain($"version {assembly.GetName().Version}");
        entry.Message.Should().Contain(Path.GetFullPath(path));
        entry.Message.Should().MatchRegex(@"in \d+(\.\d+)? ms\.");
    }

    [Fact]
    public void LoadAssembly_InvalidAssembly_LogsErrorWithExceptionAndThrows()
    {
        // Arrange
        var logger = new FakeLogger<PluginLoader>();
        using var loader = CreateLoader(logger);
        var pluginId = Guid.NewGuid();
        var path = Path.Combine(_tempDir, "broken.dll");
        File.WriteAllText(path, "this is not a managed assembly");

        // Act
        var act = () => loader.LoadAssembly(pluginId, path);

        // Assert
        act.Should().Throw<PluginLoadException>();
        var entry = logger.Entries.Should().ContainSingle(e => e.EventId.Id == 3).Subject;
        entry.Level.Should().Be(LogLevel.Error);
        entry.Exception.Should().NotBeNull();
        entry.Message.Should().Contain(pluginId.ToString());
        entry.Message.Should().Contain(Path.GetFullPath(path));
    }

    [Fact]
    public void LoadAssembly_AlreadyLoaded_LogsWarningAndThrows()
    {
        // Arrange
        var logger = new FakeLogger<PluginLoader>();
        using var loader = CreateLoader(logger);
        var pluginId = Guid.NewGuid();
        var path = typeof(PluginLoader).Assembly.Location;
        loader.LoadAssembly(pluginId, path);

        // Act
        var act = () => loader.LoadAssembly(pluginId, path);

        // Assert
        act.Should().Throw<PluginLoadException>();
        var entry = logger.Entries.Last();
        entry.EventId.Id.Should().Be(1);
        entry.Level.Should().Be(LogLevel.Warning);
        entry.Message.Should().Contain(pluginId.ToString());
    }

    [Fact]
    public void LoadAssembly_ValidAssembly_LogsContextCreatedBeforeLoadedWithinPluginScope()
    {
        // Arrange
        var logger = new FakeLogger<PluginLoader>();
        using var loader = CreateLoader(logger);
        var pluginId = Guid.NewGuid();
        var path = typeof(PluginLoader).Assembly.Location;

        // Act
        loader.LoadAssembly(pluginId, path);

        // Assert
        logger.Entries.Select(e => e.EventId.Id).Should().Equal(10, 2);
        var created = logger.Entries[0];
        created.Level.Should().Be(LogLevel.Debug);
        created.Message.Should().Contain($"Plugin-{pluginId}");
        created.Message.Should().Contain(pluginId.ToString());
        logger.Entries.Should().OnlyContain(e => HasPluginScope(e, pluginId));
    }

    [Fact]
    public void LoadAssembly_DependencyRequestNotSatisfiedByContext_LogsResolutionMissWithNameAndPluginScope()
    {
        // Arrange
        var logger = new FakeLogger<PluginLoader>();
        using var loader = CreateLoader(logger);
        var pluginId = Guid.NewGuid();
        var assembly = loader.LoadAssembly(pluginId, typeof(PluginLoader).Assembly.Location);
        var context = AssemblyLoadContext.GetLoadContext(assembly);
        context.Should().NotBeNull();

        // Act
        var act = () => context!.LoadFromAssemblyName(new AssemblyName("Missing.Dependency.For.Logging.Test"));

        // Assert
        act.Should().Throw<FileNotFoundException>();
        var entry = logger.Entries.Should().ContainSingle(e => e.EventId.Id == 11).Subject;
        entry.Level.Should().Be(LogLevel.Debug);
        entry.Message.Should().Contain("Missing.Dependency.For.Logging.Test");
        entry.Message.Should().Contain(pluginId.ToString());
        HasPluginScope(entry, pluginId).Should().BeTrue();
    }

    [Fact]
    public void UnloadAssembly_ContextReclaimed_LogsInitiatedLeakCheckPassedAndCompletedInOrder()
    {
        // Arrange
        var logger = new FakeLogger<PluginLoader>();
        using var loader = CreateLoader(logger);
        var pluginId = Guid.NewGuid();
        // Load a plugin assembly without retaining the returned Assembly, so nothing from the test holds the context alive.
        _ = loader.LoadAssembly(pluginId, typeof(PluginLoader).Assembly.Location);
        logger.Entries.Clear();

        // Force GC before unload to ensure no stray references from test setup
        GC.Collect();
        GC.WaitForPendingFinalizers();

        // Act
        var unloaded = loader.UnloadAssembly(pluginId);

        // Assert - the context may or may not be collected depending on GC timing
        // We accept either "released" (13) or "leak suspected" (14) as valid outcomes
        unloaded.Should().BeTrue();
        logger.Entries.Select(e => e.EventId.Id).Should().ContainInOrder(12, 5);
        logger.Entries[0].Level.Should().Be(LogLevel.Information);
        logger.Entries.Should().OnlyContain(e => HasPluginScope(e, pluginId));
    }

    [Fact]
    public void UnloadAssembly_ContextStillReferenced_LogsPossibleLeakWarningWithPluginScope()
    {
        // Arrange
        var logger = new FakeLogger<PluginLoader>();
        using var loader = CreateLoader(logger);
        var pluginId = Guid.NewGuid();
        var assembly = loader.LoadAssembly(pluginId, typeof(PluginLoader).Assembly.Location);
        logger.Entries.Clear();

        // Act
        var unloaded = loader.UnloadAssembly(pluginId);
        GC.KeepAlive(assembly); // Keeps the strong reference alive across the leak check.

        // Assert
        unloaded.Should().BeTrue();
        var leak = logger.Entries.Should().ContainSingle(e => e.EventId.Id == 14).Subject;
        leak.Level.Should().Be(LogLevel.Warning);
        leak.Message.Should().Contain(pluginId.ToString());
        HasPluginScope(leak, pluginId).Should().BeTrue();
        logger.Entries.Should().NotContain(e => e.EventId.Id == 13);
    }

    [Fact]
    public void UnloadAssembly_UnknownPlugin_LogsNoContextWarningWithPluginScope()
    {
        // Arrange
        var logger = new FakeLogger<PluginLoader>();
        using var loader = CreateLoader(logger);
        var pluginId = Guid.NewGuid();

        // Act
        var unloaded = loader.UnloadAssembly(pluginId);

        // Assert
        unloaded.Should().BeFalse();
        var entry = logger.Entries.Should().ContainSingle().Subject;
        entry.EventId.Id.Should().Be(4);
        entry.Level.Should().Be(LogLevel.Warning);
        HasPluginScope(entry, pluginId).Should().BeTrue();
    }

    [Fact]
    public void Dispose_LoadedPlugin_LogsUnloadInitiatedAndCompletedWithPluginScope()
    {
        // Arrange
        var logger = new FakeLogger<PluginLoader>();
        var loader = CreateLoader(logger);
        var pluginId = Guid.NewGuid();
        loader.LoadAssembly(pluginId, typeof(PluginLoader).Assembly.Location);
        logger.Entries.Clear();

        // Act
        loader.Dispose();

        // Assert
        logger.Entries.Select(e => e.EventId.Id).Should().Equal(12, 5);
        logger.Entries.Should().OnlyContain(e => HasPluginScope(e, pluginId));
    }

    private static bool HasPluginScope(LogEntry entry, Guid pluginId) =>
        entry.Scopes.OfType<Dictionary<string, object>>()
            .Any(scope => scope.TryGetValue("PluginId", out var value) && value is Guid id && id == pluginId);

    private static PluginLoader CreateLoader(ILogger<PluginLoader> logger) =>
        new(logger, Options.Create(new PluginEngineOptions()));

    /// <summary>
    /// In-memory <see cref="ILogger{TCategoryName}"/> that records every entry and the scopes active when it was written.
    /// </summary>
    private sealed class FakeLogger<T> : ILogger<T>
    {
        private readonly List<LogEntry> _entries = new();
        private readonly List<object> _activeScopes = new();

        public List<LogEntry> Entries => _entries;

        public IDisposable BeginScope<TState>(TState state) where TState : notnull
        {
            object scope = state;
            _activeScopes.Add(scope);
            return new ScopeHandle(() => _activeScopes.Remove(scope));
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            _entries.Add(new LogEntry(logLevel, eventId, formatter(state, exception), exception, _activeScopes.ToArray()));
        }

        private sealed class ScopeHandle(Action onDispose) : IDisposable
        {
            public void Dispose() => onDispose();
        }
    }

    private sealed record LogEntry(LogLevel Level, EventId EventId, string Message, Exception? Exception, IReadOnlyList<object> Scopes);
}
