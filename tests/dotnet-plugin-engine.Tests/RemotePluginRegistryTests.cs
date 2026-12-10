#nullable enable
using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using PluginEngine.Integration;
using PluginEngine.Utils.Helpers;
using Xunit;

namespace PluginEngine.Tests;

public sealed class RemotePluginRegistryTests
{
    private readonly Mock<IHttpPluginClient> _httpClientMock = new();
    private readonly MemoryCache _cache = new MemoryCache(new MemoryCacheOptions());
    private readonly Mock<ILogger<RemotePluginRegistry>> _loggerMock = new();
    private readonly VersionHelper _versionHelper = new(new Mock<ILogger<VersionHelper>>().Object);
    private readonly RemotePluginRegistry _registry;

    public RemotePluginRegistryTests()
    {
        _registry = new RemotePluginRegistry(
            _httpClientMock.Object,
            _cache,
            _loggerMock.Object,
            _versionHelper);
    }

    [Fact]
    public async Task SearchAsync_WithValidQuery_ReturnsPluginsFromHttpClient()
    {
        // Arrange
        var expectedPlugins = new List<PluginInfo>
        {
            new() { Id = Guid.NewGuid(), Name = "TestPlugin1", Version = "1.0.0", DownloadUrl = "https://example.com/plugin1.zip" },
            new() { Id = Guid.NewGuid(), Name = "TestPlugin2", Version = "2.0.0", DownloadUrl = "https://example.com/plugin2.zip" }
        };

        _httpClientMock.Setup(x => x.SearchPluginsAsync("test", 10))
            .ReturnsAsync(expectedPlugins);

        // Act
        var result = await _registry.SearchAsync("test", 10);

        // Assert
        result.Should().BeEquivalentTo(expectedPlugins);
        _cache.Get("registry_search_test_10").Should().BeEquivalentTo(expectedPlugins);
        _loggerMock.Verify(x => x.Log(
            LogLevel.Debug,
            It.IsAny<EventId>(),
            It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Registry search for 'test' returned 2 result(s)")),
            It.IsAny<Exception>(),
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()!), Times.Once);
    }

    [Fact]
    public async Task SearchAsync_WithCachedResult_ReturnsCachedPlugins()
    {
        // Arrange
        var cachedPlugins = new List<PluginInfo>
        {
            new() { Id = Guid.NewGuid(), Name = "CachedPlugin", Version = "1.0.0", DownloadUrl = "https://example.com/cached.zip" }
        };

        _cache.Set("registry_search_query_5", cachedPlugins, new MemoryCacheEntryOptions());

        // Act
        var result = await _registry.SearchAsync("query", 5);

        // Assert
        result.Should().BeEquivalentTo(cachedPlugins);
        _httpClientMock.Verify(x => x.SearchPluginsAsync(It.IsAny<string>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task SearchAsync_WithNullQuery_ThrowsArgumentException()
    {
        // Act
        var act = () => _registry.SearchAsync(null!);

        // Assert
        await act.Should().ThrowAsync<ArgumentException>(
            "because null query should throw ArgumentException");
    }

    [Fact]
    public async Task SearchAsync_WithEmptyQuery_ThrowsArgumentException()
    {
        // Act
        var act = () => _registry.SearchAsync("   ");

        // Assert
        await act.Should().ThrowAsync<ArgumentException>(
            "because whitespace query should throw ArgumentException");
    }

    [Fact]
    public async Task SearchAsync_WithNonPositiveLimit_ThrowsArgumentOutOfRangeException()
    {
        // Act
        var act = () => _registry.SearchAsync("test", 0);

        // Assert
        await act.Should().ThrowAsync<ArgumentOutOfRangeException>(
            "because limit must be positive");
    }

    [Fact]
    public async Task SearchAsync_WithNegativeLimit_ThrowsArgumentOutOfRangeException()
    {
        // Act
        var act = () => _registry.SearchAsync("test", -1);

        // Assert
        await act.Should().ThrowAsync<ArgumentOutOfRangeException>(
            "because negative limit should throw ArgumentOutOfRangeException");
    }

    [Fact]
    public async Task GetPluginAsync_WithValidPluginId_ReturnsPluginInfo()
    {
        // Arrange
        var pluginId = Guid.NewGuid();
        var expectedPlugin = new PluginInfo
        {
            Id = pluginId,
            Name = "TestPlugin",
            Version = "1.0.0",
            DownloadUrl = "https://example.com/test.zip"
        };

        _httpClientMock.Setup(x => x.GetPluginInfoAsync(pluginId))
            .ReturnsAsync(expectedPlugin);

        // Act
        var result = await _registry.GetPluginAsync(pluginId);

        // Assert
        result.Should().BeEquivalentTo(expectedPlugin);
        _cache.Get($"registry_plugin_{pluginId}").Should().BeEquivalentTo(expectedPlugin);
    }

    [Fact]
    public async Task GetPluginAsync_WithCachedResult_ReturnsCachedPlugin()
    {
        // Arrange
        var pluginId = Guid.NewGuid();
        var cachedPlugin = new PluginInfo
        {
            Id = pluginId,
            Name = "CachedPlugin",
            Version = "1.0.0",
            DownloadUrl = "https://example.com/cached.zip"
        };

        _cache.Set($"registry_plugin_{pluginId}", cachedPlugin, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(1),
            SlidingExpiration = TimeSpan.FromMinutes(30)
        });

        // Act
        var result = await _registry.GetPluginAsync(pluginId);

        // Assert
        result.Should().BeEquivalentTo(cachedPlugin);
        _httpClientMock.Verify(x => x.GetPluginInfoAsync(It.IsAny<Guid>()), Times.Never);
    }

    [Fact]
    public async Task GetPluginAsync_WithNonExistentPlugin_ReturnsNull()
    {
        // Arrange
        var pluginId = Guid.NewGuid();

        _httpClientMock.Setup(x => x.GetPluginInfoAsync(pluginId))
            .ReturnsAsync((PluginInfo?)null);

        // Act
        var result = await _registry.GetPluginAsync(pluginId);

        // Assert
        result.Should().BeNull();
        _cache.Get($"registry_plugin_{pluginId}").Should().BeNull();
    }

    [Fact]
    public async Task GetVersionsAsync_WithValidPluginId_ReturnsVersions()
    {
        // Arrange
        var pluginId = Guid.NewGuid();
        var expectedVersions = new List<PluginVersionInfo>
        {
            new() { Version = "1.0.0", PublishedAtUtc = DateTime.UtcNow.AddDays(-30), DownloadUrl = "https://example.com/v1.zip" },
            new() { Version = "2.0.0", PublishedAtUtc = DateTime.UtcNow.AddDays(-1), DownloadUrl = "https://example.com/v2.zip" }
        };

        _httpClientMock.Setup(x => x.GetPluginVersionsAsync(pluginId))
            .ReturnsAsync(expectedVersions);

        // Act
        var result = await _registry.GetVersionsAsync(pluginId);

        // Assert
        result.Should().BeEquivalentTo(expectedVersions);
        _cache.Get($"registry_versions_{pluginId}").Should().BeEquivalentTo(expectedVersions);
    }

    [Fact]
    public async Task GetVersionsAsync_WithCachedResult_ReturnsCachedVersions()
    {
        // Arrange
        var pluginId = Guid.NewGuid();
        var cachedVersions = new List<PluginVersionInfo>
        {
            new() { Version = "1.0.0", PublishedAtUtc = DateTime.UtcNow, DownloadUrl = "https://example.com/v1.zip" }
        };

        _cache.Set($"registry_versions_{pluginId}", cachedVersions, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(2)
        });

        // Act
        var result = await _registry.GetVersionsAsync(pluginId);

        // Assert
        result.Should().BeEquivalentTo(cachedVersions);
        _httpClientMock.Verify(x => x.GetPluginVersionsAsync(It.IsAny<Guid>()), Times.Never);
    }

    [Fact]
    public async Task GetVersionsAsync_WithEmptyResult_ReturnsEmptyList()
    {
        // Arrange
        var pluginId = Guid.NewGuid();

        _httpClientMock.Setup(x => x.GetPluginVersionsAsync(pluginId))
            .ReturnsAsync(new List<PluginVersionInfo>());

        // Act
        var result = await _registry.GetVersionsAsync(pluginId);

        // Assert
        result.Should().BeEmpty();
    }

    [Fact]
    public async Task DownloadPluginAsync_WithValidParameters_DownloadsAndReturnsFilePath()
    {
        // Arrange
        var pluginId = Guid.NewGuid();
        var version = "1.0.0";
        var downloadPath = "/tmp/plugins";
        var pluginInfo = new PluginInfo
        {
            Id = pluginId,
            Name = "DownloadablePlugin",
            Version = version,
            DownloadUrl = "https://example.com/plugin.dll"
        };

        _httpClientMock.Setup(x => x.GetAsync(pluginInfo.DownloadUrl))
            .ReturnsAsync(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("plugin content")
            });

        _httpClientMock.Setup(x => x.GetPluginInfoAsync(pluginId))
            .ReturnsAsync(pluginInfo);

        _httpClientMock.Setup(x => x.GetPluginVersionsAsync(pluginId))
            .ReturnsAsync(new List<PluginVersionInfo>
            {
                new() { Version = version, PublishedAtUtc = DateTime.UtcNow, DownloadUrl = pluginInfo.DownloadUrl! }
            });

        // Act
        var result = await _registry.DownloadPluginAsync(pluginId, version, downloadPath);

        // Assert
        result.Should().NotBeNullOrEmpty();
        result.Should().Contain(downloadPath);
        result.Should().Contain("DownloadablePlugin.1.0.0.dll");
        Directory.Exists(downloadPath).Should().BeTrue();
        File.Exists(result!).Should().BeTrue();
        _loggerMock.Verify(x => x.Log(
            LogLevel.Information,
            It.IsAny<EventId>(),
            It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Downloaded plugin:")),
            It.IsAny<Exception>(),
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()!), Times.Once);
    }

    [Fact]
    public async Task DownloadPluginAsync_WithNullVersion_ThrowsArgumentException()
    {
        // Arrange
        var pluginId = Guid.NewGuid();
        var downloadPath = "/tmp/plugins";

        // Act
        var act = () => _registry.DownloadPluginAsync(pluginId, null!, downloadPath);

        // Assert
        await act.Should().ThrowAsync<ArgumentException>(
            "because null version should throw ArgumentException");
    }

    [Fact]
    public async Task DownloadPluginAsync_WithEmptyVersion_ThrowsArgumentException()
    {
        // Arrange
        var pluginId = Guid.NewGuid();
        var downloadPath = "/tmp/plugins";

        // Act
        var act = () => _registry.DownloadPluginAsync(pluginId, "   ", downloadPath);

        // Assert
        await act.Should().ThrowAsync<ArgumentException>(
            "because whitespace version should throw ArgumentException");
    }

    [Fact]
    public async Task DownloadPluginAsync_WithNullDownloadPath_ThrowsArgumentException()
    {
        // Arrange
        var pluginId = Guid.NewGuid();
        var version = "1.0.0";

        // Act
        var act = () => _registry.DownloadPluginAsync(pluginId, version, null!);

        // Assert
        await act.Should().ThrowAsync<ArgumentException>(
            "because null download path should throw ArgumentException");
    }

    [Fact]
    public async Task DownloadPluginAsync_WithEmptyDownloadPath_ThrowsArgumentException()
    {
        // Arrange
        var pluginId = Guid.NewGuid();
        var version = "1.0.0";

        // Act
        var act = () => _registry.DownloadPluginAsync(pluginId, version, "   ");

        // Assert
        await act.Should().ThrowAsync<ArgumentException>(
            "because whitespace download path should throw ArgumentException");
    }

    [Fact]
    public async Task DownloadPluginAsync_WithNonExistentPlugin_ReturnsNull()
    {
        // Arrange
        var pluginId = Guid.NewGuid();
        var version = "1.0.0";
        var downloadPath = "/tmp/plugins";

        _httpClientMock.Setup(x => x.GetPluginInfoAsync(pluginId))
            .ReturnsAsync((PluginInfo?)null);

        // Act
        var result = await _registry.DownloadPluginAsync(pluginId, version, downloadPath);

        // Assert
        result.Should().BeNull();
    }

    [Fact]
    public async Task DownloadPluginAsync_WithNullDownloadUrl_ReturnsNull()
    {
        // Arrange
        var pluginId = Guid.NewGuid();
        var version = "1.0.0";
        var downloadPath = "/tmp/plugins";
        var pluginInfo = new PluginInfo
        {
            Id = pluginId,
            Name = "PluginWithoutUrl",
            Version = version,
            DownloadUrl = null
        };

        _httpClientMock.Setup(x => x.GetPluginInfoAsync(pluginId))
            .ReturnsAsync(pluginInfo);

        // Act
        var result = await _registry.DownloadPluginAsync(pluginId, version, downloadPath);

        // Assert
        result.Should().BeNull();
        _loggerMock.Verify(x => x.Log(
            LogLevel.Warning,
            It.IsAny<EventId>(),
            It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("No download URL found for plugin")),
            It.IsAny<Exception>(),
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()!), Times.Once);
    }

    [Fact]
    public async Task DownloadPluginAsync_WithFailedDownload_ReturnsNull()
    {
        // Arrange
        var pluginId = Guid.NewGuid();
        var version = "1.0.0";
        var downloadPath = "/tmp/plugins";
        var pluginInfo = new PluginInfo
        {
            Id = pluginId,
            Name = "PluginDownloadFailed",
            Version = version,
            DownloadUrl = "https://example.com/fail.zip"
        };

        _httpClientMock.Setup(x => x.GetAsync(pluginInfo.DownloadUrl))
            .ReturnsAsync(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));

        _httpClientMock.Setup(x => x.GetPluginInfoAsync(pluginId))
            .ReturnsAsync(pluginInfo);

        _httpClientMock.Setup(x => x.GetPluginVersionsAsync(pluginId))
            .ReturnsAsync(new List<PluginVersionInfo>
            {
                new() { Version = version, PublishedAtUtc = DateTime.UtcNow, DownloadUrl = pluginInfo.DownloadUrl! }
            });

        // Act
        var result = await _registry.DownloadPluginAsync(pluginId, version, downloadPath);

        // Assert
        result.Should().BeNull();
        _loggerMock.Verify(x => x.Log(
            LogLevel.Error,
            It.IsAny<EventId>(),
            It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Failed to download plugin")),
            It.IsAny<Exception>(),
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()!), Times.Once);
    }

    [Fact]
    public async Task PublishPluginAsync_WithValidParameters_PublishesAndReturnsTrue()
    {
        // Arrange
        var filePath = "/tmp/test-plugin.dll";
        var metadata = new PluginPublishMetadata
        {
            PluginName = "TestPlugin",
            Version = "1.0.0",
            Description = "A test plugin",
            Author = "TestAuthor"
        };

        _httpClientMock.Setup(x => x.UploadPluginAsync(filePath, It.IsAny<string>()))
            .ReturnsAsync(true);

        File.WriteAllText(filePath, "test content");

        try
        {
            // Act
            var result = await _registry.PublishPluginAsync(filePath, metadata);

            // Assert
            result.Should().BeTrue();
            _loggerMock.Verify(x => x.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Published plugin to registry")),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()!), Times.Once);
        }
        finally
        {
            File.Delete(filePath);
        }
    }

    [Fact]
    public async Task PublishPluginAsync_WithNullFilePath_ThrowsArgumentException()
    {
        // Arrange
        var metadata = new PluginPublishMetadata
        {
            PluginName = "TestPlugin",
            Version = "1.0.0",
            Description = "A test plugin",
            Author = "TestAuthor"
        };

        // Act
        var act = () => _registry.PublishPluginAsync(null!, metadata);

        // Assert
        await act.Should().ThrowAsync<ArgumentException>(
            "because null file path should throw ArgumentException");
    }

    [Fact]
    public async Task PublishPluginAsync_WithEmptyFilePath_ThrowsArgumentException()
    {
        // Arrange
        var metadata = new PluginPublishMetadata
        {
            PluginName = "TestPlugin",
            Version = "1.0.0",
            Description = "A test plugin",
            Author = "TestAuthor"
        };

        // Act
        var act = () => _registry.PublishPluginAsync("   ", metadata);

        // Assert
        await act.Should().ThrowAsync<ArgumentException>(
            "because whitespace file path should throw ArgumentException");
    }

    [Fact]
    public async Task PublishPluginAsync_WithNullMetadata_ThrowsArgumentNullException()
    {
        // Arrange
        var filePath = "/tmp/test-plugin.dll";

        // Act
        var act = () => _registry.PublishPluginAsync(filePath, null!);

        // Assert
        await act.Should().ThrowAsync<ArgumentNullException>(
            "because null metadata should throw ArgumentNullException");
    }

    [Fact]
    public async Task PublishPluginAsync_WithNonExistentFile_ReturnsFalse()
    {
        // Arrange
        var filePath = "/tmp/nonexistent.dll";
        var metadata = new PluginPublishMetadata
        {
            PluginName = "TestPlugin",
            Version = "1.0.0",
            Description = "A test plugin",
            Author = "TestAuthor"
        };

        // Act
        var result = await _registry.PublishPluginAsync(filePath, metadata);

        // Assert
        result.Should().BeFalse();
        _loggerMock.Verify(x => x.Log(
            LogLevel.Error,
            It.IsAny<EventId>(),
            It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Plugin file not found")),
            It.IsAny<Exception>(),
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()!), Times.Once);
    }

    [Fact]
    public async Task PublishPluginAsync_WithUploadFailure_ReturnsFalse()
    {
        // Arrange
        var filePath = "/tmp/test-plugin.dll";
        var metadata = new PluginPublishMetadata
        {
            PluginName = "TestPlugin",
            Version = "1.0.0",
            Description = "A test plugin",
            Author = "TestAuthor"
        };

        _httpClientMock.Setup(x => x.UploadPluginAsync(filePath, It.IsAny<string>()))
            .ReturnsAsync(false);

        File.WriteAllText(filePath, "test content");

        try
        {
            // Act
            var result = await _registry.PublishPluginAsync(filePath, metadata);

            // Assert
            result.Should().BeFalse();
        }
        finally
        {
            File.Delete(filePath);
        }
    }

    [Fact]
    public void InvalidateCache_RemovesAllPluginCacheEntries()
    {
        // Arrange
        var pluginId = Guid.NewGuid();
        var pluginInfo = new PluginInfo
        {
            Id = pluginId,
            Name = "TestPlugin",
            Version = "1.0.0",
            DownloadUrl = "https://example.com/test.zip"
        };
        var versions = new List<PluginVersionInfo>
        {
            new() { Version = "1.0.0", PublishedAtUtc = DateTime.UtcNow, DownloadUrl = "https://example.com/v1.zip" }
        };

        _cache.Set($"registry_plugin_{pluginId}", pluginInfo, new MemoryCacheEntryOptions());
        _cache.Set($"registry_versions_{pluginId}", versions, new MemoryCacheEntryOptions());

        // Verify cache entries exist
        _cache.TryGetValue($"registry_plugin_{pluginId}", out _).Should().BeTrue();
        _cache.TryGetValue($"registry_versions_{pluginId}", out _).Should().BeTrue();

        // Act
        _registry.InvalidateCache(pluginId);

        // Assert
        _cache.TryGetValue($"registry_plugin_{pluginId}", out _).Should().BeFalse();
        _cache.TryGetValue($"registry_versions_{pluginId}", out _).Should().BeFalse();
    }

    [Fact]
    public void PluginVersionInfo_Properties_WorkCorrectly()
    {
        // Arrange
        var publishedAt = DateTime.UtcNow;
        var versionInfo = new PluginVersionInfo
        {
            Version = "2.0.0",
            PublishedAtUtc = publishedAt,
            DownloadUrl = "https://example.com/v2.zip",
            IsStable = true,
            IsPrerelease = false,
            ReleaseNotes = "Major improvements"
        };

        // Assert
        versionInfo.Version.Should().Be("2.0.0");
        versionInfo.PublishedAtUtc.Should().Be(publishedAt);
        versionInfo.DownloadUrl.Should().Be("https://example.com/v2.zip");
        versionInfo.IsStable.Should().BeTrue();
        versionInfo.IsPrerelease.Should().BeFalse();
        versionInfo.ReleaseNotes.Should().Be("Major improvements");
    }

    [Fact]
    public void PluginPublishMetadata_Properties_WorkCorrectly()
    {
        // Arrange
        var metadata = new PluginPublishMetadata
        {
            PluginName = "TestPlugin",
            Version = "1.0.0",
            Description = "A test plugin",
            Author = "TestAuthor",
            Company = "TestCompany",
            Tags = new List<string> { "test", "plugin" },
            LicenseType = "MIT"
        };

        // Assert
        metadata.PluginName.Should().Be("TestPlugin");
        metadata.Version.Should().Be("1.0.0");
        metadata.Description.Should().Be("A test plugin");
        metadata.Author.Should().Be("TestAuthor");
        metadata.Company.Should().Be("TestCompany");
        metadata.Tags.Should().BeEquivalentTo(new List<string> { "test", "plugin" });
        metadata.LicenseType.Should().Be("MIT");
    }

    private const string RegistryBaseUrl = "https://registry.test";

    [Theory]
    [InlineData("../escaped")]
    [InlineData("nested/escaped")]
    [InlineData("..\\escaped")]
    public async Task DownloadPluginAsync_WithTraversalName_ReturnsNullAndWritesNothing(string name)
    {
        // Arrange
        var root = CreateTempRoot();
        try
        {
            var pluginId = Guid.NewGuid();
            var downloadPath = Path.Combine(root, "plugins");
            var latest = new PluginInfo
            {
                Id = pluginId,
                Name = name,
                Version = "1.0.0",
                DownloadUrl = "https://example.com/plugin.dll"
            };
            var handler = CreateRegistryHandler(pluginId, latest);
            var registry = CreateRegistry(handler, RemotePluginRegistry.DefaultMaxDownloadBytes);

            // Act
            var result = await registry.DownloadPluginAsync(pluginId, "1.0.0", downloadPath);

            // Assert
            result.Should().BeNull();
            Directory.GetFileSystemEntries(root).Should().BeEmpty("nothing may be written inside or outside the download directory");
            handler.RequestedUrls.Should().NotContain(url => url.StartsWith("https://example.com", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadPluginAsync_WithAbsolutePathName_ReturnsNullAndWritesNothing()
    {
        // Arrange
        var root = CreateTempRoot();
        try
        {
            var pluginId = Guid.NewGuid();
            var downloadPath = Path.Combine(root, "plugins");
            var latest = new PluginInfo
            {
                Id = pluginId,
                Name = Path.Combine(root, "absolute-escape"),
                Version = "1.0.0",
                DownloadUrl = "https://example.com/plugin.dll"
            };
            var registry = CreateRegistry(CreateRegistryHandler(pluginId, latest), RemotePluginRegistry.DefaultMaxDownloadBytes);

            // Act
            var result = await registry.DownloadPluginAsync(pluginId, "1.0.0", downloadPath);

            // Assert
            result.Should().BeNull();
            Directory.GetFileSystemEntries(root).Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadPluginAsync_WithStreamedPayloadAboveLimit_ReturnsNullAndLeavesNoFile()
    {
        // Arrange
        var root = CreateTempRoot();
        try
        {
            var pluginId = Guid.NewGuid();
            var downloadPath = Path.Combine(root, "plugins");
            var downloadUrl = "https://example.com/big.dll";
            var latest = new PluginInfo { Id = pluginId, Name = "BigPlugin", Version = "1.0.0", DownloadUrl = downloadUrl };
            var handler = CreateRegistryHandler(pluginId, latest, VersionEntry("1.0.0", downloadUrl))
                .Route(downloadUrl, () => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    // StreamContent declares no length, so the limit must be enforced while copying.
                    Content = new StreamContent(new MemoryStream(new byte[64]))
                });
            var registry = CreateRegistry(handler, maxDownloadBytes: 16);

            // Act
            var result = await registry.DownloadPluginAsync(pluginId, "1.0.0", downloadPath);

            // Assert
            result.Should().BeNull();
            Directory.GetFiles(root, "*", SearchOption.AllDirectories).Should().BeEmpty("the partial download must be removed");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadPluginAsync_WithDeclaredLengthAboveLimit_ReturnsNullWithoutWritingFile()
    {
        // Arrange
        var root = CreateTempRoot();
        try
        {
            var pluginId = Guid.NewGuid();
            var downloadPath = Path.Combine(root, "plugins");
            var downloadUrl = "https://example.com/big.dll";
            var latest = new PluginInfo { Id = pluginId, Name = "BigPlugin", Version = "1.0.0", DownloadUrl = downloadUrl };
            var handler = CreateRegistryHandler(pluginId, latest, VersionEntry("1.0.0", downloadUrl))
                .Route(downloadUrl, () => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(new string('x', 64))
                });
            var registry = CreateRegistry(handler, maxDownloadBytes: 16);

            // Act
            var result = await registry.DownloadPluginAsync(pluginId, "1.0.0", downloadPath);

            // Assert
            result.Should().BeNull();
            Directory.GetFiles(root, "*", SearchOption.AllDirectories).Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadPluginAsync_WithRequestedOlderVersion_DownloadsThatVersionFromVersionsEndpoint()
    {
        // Arrange
        var root = CreateTempRoot();
        try
        {
            var pluginId = Guid.NewGuid();
            var downloadPath = Path.Combine(root, "plugins");
            var latestUrl = "https://example.com/plugin-2.0.0.dll";
            var olderUrl = "https://example.com/plugin-1.0.0.dll";
            var latest = new PluginInfo { Id = pluginId, Name = "Downloadable", Version = "2.0.0", DownloadUrl = latestUrl };
            var handler = CreateRegistryHandler(pluginId, latest,
                    VersionEntry("1.0.0", olderUrl),
                    VersionEntry("2.0.0", latestUrl))
                .Route(latestUrl, () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("v2 payload") })
                .Route(olderUrl, () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("v1 payload") });
            var registry = CreateRegistry(handler, RemotePluginRegistry.DefaultMaxDownloadBytes);

            // Act
            var result = await registry.DownloadPluginAsync(pluginId, "1.0.0", downloadPath);

            // Assert
            result.Should().Be(Path.Combine(downloadPath, "Downloadable.1.0.0.dll"));
            (await File.ReadAllTextAsync(result!)).Should().Be("v1 payload");
            handler.RequestedUrls.Should().NotContain(latestUrl, "the latest download URL must not be used for an older version");
            Directory.GetFiles(downloadPath).Should().HaveCount(1, "no temporary file may remain after success");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadPluginAsync_WithVersionNotListedByRegistry_ReturnsNullWithoutDownloading()
    {
        // Arrange
        var root = CreateTempRoot();
        try
        {
            var pluginId = Guid.NewGuid();
            var downloadPath = Path.Combine(root, "plugins");
            var latestUrl = "https://example.com/plugin-2.0.0.dll";
            var latest = new PluginInfo { Id = pluginId, Name = "Downloadable", Version = "2.0.0", DownloadUrl = latestUrl };
            var handler = CreateRegistryHandler(pluginId, latest, VersionEntry("2.0.0", latestUrl));
            var registry = CreateRegistry(handler, RemotePluginRegistry.DefaultMaxDownloadBytes);

            // Act
            var result = await registry.DownloadPluginAsync(pluginId, "1.0.0", downloadPath);

            // Assert
            result.Should().BeNull();
            handler.RequestedUrls.Should().NotContain(latestUrl);
            Directory.GetFileSystemEntries(root).Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string CreateTempRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), $"plugin-registry-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        return root;
    }

    private static PluginVersionInfo VersionEntry(string version, string downloadUrl)
        => new() { Version = version, PublishedAtUtc = DateTime.UtcNow, DownloadUrl = downloadUrl };

    private static FakeRegistryHandler CreateRegistryHandler(Guid pluginId, PluginInfo latest, params PluginVersionInfo[] versions)
    {
        return new FakeRegistryHandler()
            .Route($"{RegistryBaseUrl}/plugins/{pluginId}", () => JsonResponse(latest))
            .Route($"{RegistryBaseUrl}/plugins/{pluginId}/versions", () => JsonResponse(versions.ToList()));
    }

    private static RemotePluginRegistry CreateRegistry(HttpMessageHandler handler, long maxDownloadBytes)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["PluginRegistry:BaseUrl"] = RegistryBaseUrl })
            .Build();
        // HttpPluginClient currently declares PluginUpdateInfo's required members, so they must be satisfied here.
        var httpClient = new HttpPluginClient(new HttpClient(handler), NullLogger<HttpPluginClient>.Instance, configuration)
        {
            PluginId = Guid.Empty,
            CurrentVersion = string.Empty,
            AvailableVersion = string.Empty,
            DownloadUrl = string.Empty
        };

        return new RemotePluginRegistry(
            httpClient,
            new MemoryCache(new MemoryCacheOptions()),
            NullLogger<RemotePluginRegistry>.Instance,
            new VersionHelper(NullLogger<VersionHelper>.Instance))
        {
            MaxDownloadBytes = maxDownloadBytes
        };
    }

    private static HttpResponseMessage JsonResponse<T>(T value)
        => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value)) };

    /// <summary>
    /// Serves canned responses keyed by absolute request URL and records every URL requested.
    /// Unrouted URLs answer 404.
    /// </summary>
    private sealed class FakeRegistryHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, Func<HttpResponseMessage>> _routes = new(StringComparer.Ordinal);

        public List<string> RequestedUrls { get; } = [];

        public FakeRegistryHandler Route(string url, Func<HttpResponseMessage> respond)
        {
            _routes[url] = respond;
            return this;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            RequestedUrls.Add(url);

            var response = _routes.TryGetValue(url, out var respond)
                ? respond()
                : new HttpResponseMessage(HttpStatusCode.NotFound);

            return Task.FromResult(response);
        }
    }
}
