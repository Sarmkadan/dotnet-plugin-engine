#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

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

    private static PluginLoader CreateLoader(ILogger<PluginLoader> logger) =>
        new(logger, Options.Create(new PluginEngineOptions()));

    /// <summary>
    /// In-memory <see cref="ILogger{TCategoryName}"/> that records every entry for assertions.
    /// </summary>
    private sealed class FakeLogger<T> : ILogger<T>
    {
        private readonly List<LogEntry> _entries = new();

        public IReadOnlyList<LogEntry> Entries => _entries;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            _entries.Add(new LogEntry(logLevel, eventId, formatter(state, exception), exception));
        }
    }

    private sealed record LogEntry(LogLevel Level, EventId EventId, string Message, Exception? Exception);
}
