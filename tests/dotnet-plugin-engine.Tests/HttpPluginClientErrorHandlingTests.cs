#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using PluginEngine.Integration;
using Xunit;

namespace PluginEngine.Tests;

/// <summary>
/// Tests the error handling contract of <see cref="HttpPluginClient"/> for the search and
/// version listing calls: caller cancellation propagates, while internal timeouts, HTTP
/// failures and malformed payloads degrade to an empty list. Uses a fake HTTP handler so
/// no network access is required.
/// </summary>
public sealed class HttpPluginClientErrorHandlingTests
{
    private const string RegistryBaseUrl = "https://registry.test";
    private const string RegistryBaseUrlConfigKey = "PluginRegistry:BaseUrl";

    [Fact]
    public async Task SearchPluginsAsync_CallerCancelled_ThrowsOperationCanceledException()
    {
        // Arrange
        using var handler = new FakeHttpMessageHandler(NeverRespond);
        using var httpClient = new HttpClient(handler);
        var client = CreateClient(httpClient, RegistryBaseUrl);
        using var cts = new CancellationTokenSource();

        // Act
        var task = client.SearchPluginsAsync("logging", 20, cts.Token);
        cts.Cancel();

        // Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }

    [Fact]
    public async Task SearchPluginsAsync_InternalTimeout_ReturnsEmptyList()
    {
        // Arrange: the handler never answers, so the internal PluginSearchTimeout (15 s) fires.
        using var handler = new FakeHttpMessageHandler(NeverRespond);
        using var httpClient = new HttpClient(handler);
        var client = CreateClient(httpClient, RegistryBaseUrl);

        // Act
        var result = await client.SearchPluginsAsync("logging", 20, CancellationToken.None);

        // Assert
        result.Should().BeEmpty();
        handler.RequestUris.Should().HaveCount(1);
    }

    [Fact]
    public async Task SearchPluginsAsync_NonSuccessStatus_ReturnsEmptyList()
    {
        // Arrange
        using var handler = new FakeHttpMessageHandler(Respond(HttpStatusCode.InternalServerError, "[]"));
        using var httpClient = new HttpClient(handler);
        var client = CreateClient(httpClient, RegistryBaseUrl);

        // Act
        var result = await client.SearchPluginsAsync("logging", 20, CancellationToken.None);

        // Assert
        result.Should().BeEmpty();
    }

    [Fact]
    public async Task SearchPluginsAsync_MalformedJson_ReturnsEmptyList()
    {
        // Arrange
        using var handler = new FakeHttpMessageHandler(Respond(HttpStatusCode.OK, "[{ not valid json"));
        using var httpClient = new HttpClient(handler);
        var client = CreateClient(httpClient, RegistryBaseUrl);

        // Act
        var result = await client.SearchPluginsAsync("logging", 20, CancellationToken.None);

        // Assert
        result.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task SearchPluginsAsync_EmptyBaseUrl_ReturnsEmptyListWithoutHttpCall(string? baseUrl)
    {
        // Arrange
        using var handler = new FakeHttpMessageHandler(Respond(HttpStatusCode.OK, "[]"));
        using var httpClient = new HttpClient(handler);
        var client = CreateClient(httpClient, baseUrl);

        // Act
        var result = await client.SearchPluginsAsync("logging", 20, CancellationToken.None);

        // Assert
        result.Should().BeEmpty();
        handler.RequestUris.Should().BeEmpty();
    }

    [Fact]
    public async Task SearchPluginsAsync_Query_IsEscapedInRequestUri()
    {
        // Arrange
        using var handler = new FakeHttpMessageHandler(Respond(HttpStatusCode.OK, "[]"));
        using var httpClient = new HttpClient(handler);
        var client = CreateClient(httpClient, RegistryBaseUrl);

        // Act
        await client.SearchPluginsAsync("a b&c=d/é", 20);

        // Assert
        handler.RequestUris.Should().ContainSingle()
            .Which.Query.Should().Be("?query=a%20b%26c%3Dd%2F%C3%A9&limit=20");
    }

    [Fact]
    public async Task SearchPluginsAsync_GermanCulture_FormatsLimitWithoutGroupSeparator()
    {
        // Arrange
        using var handler = new FakeHttpMessageHandler(Respond(HttpStatusCode.OK, "[]"));
        using var httpClient = new HttpClient(handler);
        var client = CreateClient(httpClient, RegistryBaseUrl);
        var originalCulture = CultureInfo.CurrentCulture;

        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");

            // Act
            await client.SearchPluginsAsync("x", 1000);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }

        // Assert
        handler.RequestUris.Should().ContainSingle()
            .Which.Query.Should().Be("?query=x&limit=1000");
    }

    [Fact]
    public async Task GetPluginVersionsAsync_CallerCancelled_ThrowsOperationCanceledException()
    {
        // Arrange
        using var handler = new FakeHttpMessageHandler(NeverRespond);
        using var httpClient = new HttpClient(handler);
        var client = CreateClient(httpClient, RegistryBaseUrl);
        using var cts = new CancellationTokenSource();

        // Act
        var task = client.GetPluginVersionsAsync(Guid.NewGuid(), cts.Token);
        cts.Cancel();

        // Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }

    [Fact]
    public async Task GetPluginVersionsAsync_InternalTimeout_ReturnsEmptyList()
    {
        // Arrange: the handler never answers, so the internal PluginVersionsTimeout (15 s) fires.
        using var handler = new FakeHttpMessageHandler(NeverRespond);
        using var httpClient = new HttpClient(handler);
        var client = CreateClient(httpClient, RegistryBaseUrl);

        // Act
        var result = await client.GetPluginVersionsAsync(Guid.NewGuid(), CancellationToken.None);

        // Assert
        result.Should().BeEmpty();
        handler.RequestUris.Should().HaveCount(1);
    }

    [Fact]
    public async Task GetPluginVersionsAsync_NonSuccessStatus_ReturnsEmptyList()
    {
        // Arrange
        using var handler = new FakeHttpMessageHandler(Respond(HttpStatusCode.NotFound, "[]"));
        using var httpClient = new HttpClient(handler);
        var client = CreateClient(httpClient, RegistryBaseUrl);

        // Act
        var result = await client.GetPluginVersionsAsync(Guid.NewGuid());

        // Assert
        result.Should().BeEmpty();
    }

    [Fact]
    public async Task GetPluginVersionsAsync_MalformedJson_ReturnsEmptyList()
    {
        // Arrange
        using var handler = new FakeHttpMessageHandler(Respond(HttpStatusCode.OK, "{\"versions\": [}"));
        using var httpClient = new HttpClient(handler);
        var client = CreateClient(httpClient, RegistryBaseUrl);

        // Act
        var result = await client.GetPluginVersionsAsync(Guid.NewGuid());

        // Assert
        result.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task GetPluginVersionsAsync_EmptyBaseUrl_ReturnsEmptyListWithoutHttpCall(string? baseUrl)
    {
        // Arrange
        using var handler = new FakeHttpMessageHandler(Respond(HttpStatusCode.OK, "[]"));
        using var httpClient = new HttpClient(handler);
        var client = CreateClient(httpClient, baseUrl);

        // Act
        var result = await client.GetPluginVersionsAsync(Guid.NewGuid());

        // Assert
        result.Should().BeEmpty();
        handler.RequestUris.Should().BeEmpty();
    }

    private static HttpPluginClient CreateClient(HttpClient httpClient, string? baseUrl)
    {
        var configuration = new Mock<IConfiguration>();
        configuration.Setup(c => c[RegistryBaseUrlConfigKey]).Returns(baseUrl);

        // The public constructor is not callable from C# source: the class declares required members
        // (PluginId, CurrentVersion, AvailableVersion, DownloadUrl) and the constructor does not carry
        // [SetsRequiredMembers], so `new HttpPluginClient(...)` fails with CS9035. Activator bypasses that
        // compile-time check, the same way the DI container constructs the type at runtime.
        return (HttpPluginClient)Activator.CreateInstance(
            typeof(HttpPluginClient),
            httpClient,
            NullLogger<HttpPluginClient>.Instance,
            configuration.Object)!;
    }

    private static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Respond(
        HttpStatusCode statusCode,
        string body) =>
        (_, _) => Task.FromResult(new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        });

    private static async Task<HttpResponseMessage> NeverRespond(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.Infinite, cancellationToken);
        return new HttpResponseMessage(HttpStatusCode.OK);
    }

    /// <summary>
    /// Fake handler that records every request URI and delegates the response to a callback.
    /// </summary>
    private sealed class FakeHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _respond;
        private readonly List<Uri> _requestUris = [];

        public FakeHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        {
            _respond = respond;
        }

        public IReadOnlyList<Uri> RequestUris => _requestUris;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _requestUris.Add(request.RequestUri!);
            return _respond(request, cancellationToken);
        }
    }
}
