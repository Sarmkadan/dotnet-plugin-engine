using System;
using FluentAssertions;
using PluginEngine.Configuration;
using Xunit;

namespace PluginEngine.Tests;

public class WebhookEventFilterTests
{
    [Fact]
    public void IsEventAllowed_NoFilters_ReturnsTrueForAnyEventType()
    {
        // Arrange
        var configuration = new WebhookConfiguration();

        // Act
        var allowed = configuration.IsEventAllowed("plugin.created");

        // Assert
        allowed.Should().BeTrue();
    }

    [Fact]
    public void IsEventAllowed_ListedEventType_ReturnsTrue()
    {
        // Arrange
        var configuration = new WebhookConfiguration().WithEventFilters("plugin.created", "plugin.deleted");

        // Act
        var allowed = configuration.IsEventAllowed("plugin.deleted");

        // Assert
        allowed.Should().BeTrue();
    }

    [Fact]
    public void IsEventAllowed_UnlistedEventType_ReturnsFalse()
    {
        // Arrange
        var configuration = new WebhookConfiguration().WithEventFilters("plugin.created");

        // Act
        var allowed = configuration.IsEventAllowed("plugin.deleted");

        // Assert
        allowed.Should().BeFalse();
    }

    [Fact]
    public void IsEventAllowed_DifferentCasing_ReturnsFalse()
    {
        // Arrange
        var configuration = new WebhookConfiguration().WithEventFilters("plugin.created");

        // Act
        var allowed = configuration.IsEventAllowed("Plugin.Created");

        // Assert
        allowed.Should().BeFalse();
    }

    [Fact]
    public void IsEventAllowed_NullEventType_ThrowsArgumentNullException()
    {
        // Arrange
        var configuration = new WebhookConfiguration();

        // Act
        var act = () => configuration.IsEventAllowed(null!);

        // Assert
        act.Should().Throw<ArgumentNullException>();
    }
}
