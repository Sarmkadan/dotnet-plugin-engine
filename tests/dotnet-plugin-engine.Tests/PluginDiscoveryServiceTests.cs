namespace dotnet_plugin_engine.Tests;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using PluginEngine.Utils.Helpers;
using Xunit;

/// <summary>
/// Tests for the PluginDiscoveryService class.
/// </summary>
public class PluginDiscoveryServiceTests
{
    private static PluginDiscoveryService CreateService() =>
        new(
            new FileSystemHelper(NullLogger<FileSystemHelper>.Instance),
            new VersionHelper(NullLogger<VersionHelper>.Instance),
            NullLogger<PluginDiscoveryService>.Instance);

    [Fact]
    public async Task InspectPluginAsync_PopulatesVersion_WhenInspectingTestAssembly()
    {
        // Arrange
        var service = CreateService();
        var assemblyPath = typeof(PluginDiscoveryServiceTests).Assembly.Location;

        // Act
        var result = await service.InspectPluginAsync(assemblyPath);

        // Assert
        Assert.NotNull(result);
        Assert.True(result.IsValid);
        Assert.Equal(typeof(PluginDiscoveryServiceTests).Assembly.GetName().Version?.ToString(), result.Version);
    }

    [Fact]
    public async Task InspectPluginAsync_ReadsStringAttributes_WhenInspectingTestAssembly()
    {
        // Arrange
        var assembly = typeof(PluginDiscoveryServiceTests).Assembly;
        var service = CreateService();

        // Act
        var result = await service.InspectPluginAsync(assembly.Location);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(assembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product, result.ProductName);
        Assert.Equal(assembly.GetCustomAttribute<AssemblyCompanyAttribute>()?.Company, result.Company);
        Assert.Equal(assembly.GetCustomAttribute<AssemblyDescriptionAttribute>()?.Description, result.Description);
    }

    [Fact]
    public async Task InspectPluginAsync_DoesNotLoadCopiedAssemblyIntoDefaultContext()
    {
        // Arrange
        var service = CreateService();
        var tempDirectory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var copiedPath = Path.Combine(tempDirectory, Path.GetFileName(typeof(PluginDiscoveryServiceTests).Assembly.Location));
        Directory.CreateDirectory(tempDirectory);
        File.Copy(typeof(PluginDiscoveryServiceTests).Assembly.Location, copiedPath);

        try
        {
            var before = AssemblyLoadContext.Default.Assemblies.ToHashSet();

            // Act
            var result = await service.InspectPluginAsync(copiedPath);

            // Assert
            Assert.NotNull(result);
            Assert.True(result.IsValid);
            Assert.NotNull(result.Version);
            var added = AssemblyLoadContext.Default.Assemblies.Where(a => !before.Contains(a)).ToList();
            Assert.Empty(added);
        }
        finally
        {
            Directory.Delete(tempDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task InspectPluginAsync_ReturnsInvalidCandidate_WhenFileIsNotAssembly()
    {
        // Arrange
        var service = CreateService();
        var tempDirectory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var filePath = Path.Combine(tempDirectory, "not-an-assembly.dll");
        Directory.CreateDirectory(tempDirectory);
        File.WriteAllBytes(filePath, new byte[] { 0x4D, 0x5A, 0x00, 0x01, 0x02, 0x03 });

        try
        {
            // Act
            var result = await service.InspectPluginAsync(filePath);

            // Assert
            Assert.NotNull(result);
            Assert.False(result.IsValid);
            Assert.Null(result.Version);
        }
        finally
        {
            Directory.Delete(tempDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task FilterPlugins_KeepsCandidate_WhenVersionMeetsMinimumVersion()
    {
        // Arrange
        var service = CreateService();
        var candidate = await service.InspectPluginAsync(typeof(PluginDiscoveryServiceTests).Assembly.Location);
        Assert.NotNull(candidate);

        var filter = new PluginDiscoveryFilter { MinimumVersionInfo = candidate.Version };

        // Act
        var result = service.FilterPlugins(new List<PluginCandidateInfo> { candidate }, filter);

        // Assert
        Assert.Single(result);
    }

    [Fact]
    public void FilterPlugins_ReturnsEmptyList_WhenCandidatesListIsEmpty()
    {
        // Arrange
        var service = CreateService();

        // Act
        var result = service.FilterPlugins(new List<PluginCandidateInfo>());

        // Assert
        Assert.Empty(result);
    }

    [Fact]
    public void FilterPlugins_ReturnsFilteredPlugins_WhenCandidatesListIsNotEmpty()
    {
        // Arrange
        var service = CreateService();

        var candidates = new List<PluginCandidateInfo>
        {
            CreateCandidate(isValid: true),
            CreateCandidate(isValid: false),
            CreateCandidate(isValid: true)
        };

        // Act
        var result = service.FilterPlugins(candidates);

        // Assert
        Assert.Equal(2, result.Count);
    }

    [Fact]
    public void FilterPlugins_KeepsOnlyMatchingNames_WhenNamePatternIsCaseSensitive()
    {
        // Arrange
        var service = CreateService();
        var matching = CreateCandidate(isValid: true);
        matching.AssemblyName = "plugin-alpha";
        var other = CreateCandidate(isValid: true);
        other.AssemblyName = "other";
        var filter = new PluginDiscoveryFilter { NamePattern = "^plugin" };

        // Act
        var result = service.FilterPlugins(new List<PluginCandidateInfo> { matching, other }, filter);

        // Assert
        Assert.Single(result);
        Assert.Same(matching, result[0]);
    }

    [Fact]
    public void FilterPlugins_ReturnsNoMatch_WhenNamePatternDiffersOnlyInCaseAndIgnoreCaseIsDisabled()
    {
        // Arrange
        var service = CreateService();
        var candidate = CreateCandidate(isValid: true);
        candidate.AssemblyName = "Plugin-Alpha";
        var filter = new PluginDiscoveryFilter { NamePattern = "^plugin", NamePatternIgnoreCase = false };

        // Act
        var result = service.FilterPlugins(new List<PluginCandidateInfo> { candidate }, filter);

        // Assert
        Assert.Empty(result);
    }

    [Fact]
    public void FilterPlugins_MatchesRegardlessOfCase_WhenNamePatternIgnoreCaseIsEnabled()
    {
        // Arrange
        var service = CreateService();
        var candidate = CreateCandidate(isValid: true);
        candidate.AssemblyName = "Plugin-Alpha";
        var filter = new PluginDiscoveryFilter { NamePattern = "^plugin", NamePatternIgnoreCase = true };

        // Act
        var result = service.FilterPlugins(new List<PluginCandidateInfo> { candidate }, filter);

        // Assert
        Assert.Single(result);
    }

    [Fact]
    public void FilterPlugins_ThrowsArgumentException_WhenNamePatternIsInvalid()
    {
        // Arrange
        var service = CreateService();
        var candidates = new List<PluginCandidateInfo> { CreateCandidate(isValid: true) };
        var filter = new PluginDiscoveryFilter { NamePattern = "(unclosed" };

        // Act
        var exception = Assert.Throws<ArgumentException>(() => service.FilterPlugins(candidates, filter));

        // Assert
        Assert.Contains("NamePattern", exception.Message);
        Assert.IsType<System.Text.RegularExpressions.RegexParseException>(exception.InnerException);
    }

    [Fact]
    public void FilterPlugins_ReturnsNoMatchQuickly_WhenNamePatternExceedsTimeout()
    {
        // Arrange
        var service = CreateService();
        var candidate = CreateCandidate(isValid: true);
        candidate.AssemblyName = new string('a', 30) + "!";
        var filter = new PluginDiscoveryFilter
        {
            NamePattern = "(a+)+$",
            NamePatternTimeout = TimeSpan.FromMilliseconds(50)
        };
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        // Act
        var result = service.FilterPlugins(new List<PluginCandidateInfo> { candidate }, filter);

        // Assert
        stopwatch.Stop();
        Assert.Empty(result);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"Filtering took {stopwatch.Elapsed}.");
    }

    [Fact]
    public void GetStatistics_ReturnsStatistics_WhenCandidatesListIsNotEmpty()
    {
        // Arrange
        var service = CreateService();

        var candidates = new List<PluginCandidateInfo>
        {
            CreateCandidate(isValid: true),
            CreateCandidate(isValid: false),
            CreateCandidate(isValid: true)
        };

        // Act
        var result = service.GetStatistics(candidates);

        // Assert
        Assert.Equal(3, result.TotalCandidates);
        Assert.Equal(2, result.ValidPlugins);
        Assert.Equal(1, result.InvalidPlugins);
    }

    private static PluginCandidateInfo CreateCandidate(bool isValid) => new()
    {
        FilePath = "plugin.dll",
        FileName = "plugin.dll",
        AssemblyName = "plugin",
        FileSize = 1,
        ModifiedAtUtc = DateTime.UtcNow,
        IsValid = isValid,
        DiscoveredAtUtc = DateTime.UtcNow
    };
}
