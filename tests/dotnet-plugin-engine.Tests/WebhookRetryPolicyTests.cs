using System;
using FluentAssertions;
using PluginEngine.Configuration;
using Xunit;

namespace PluginEngine.Tests;

public class WebhookRetryPolicyTests
{
    [Theory]
    [InlineData(1, 1000)]
    [InlineData(2, 2000)]
    [InlineData(3, 4000)]
    public void GetDelayForAttempt_EarlyAttempts_ReturnsExponentialDelay(int attemptNumber, int expectedDelayMs)
    {
        // Arrange
        var policy = new WebhookRetryPolicy();

        // Act
        var delay = policy.GetDelayForAttempt(attemptNumber);

        // Assert
        delay.Should().Be(expectedDelayMs);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(10_000)]
    public void GetDelayForAttempt_LargeAttempt_ReturnsMaxDelayWithoutOverflow(int attemptNumber)
    {
        // Arrange
        var policy = new WebhookRetryPolicy();

        // Act
        var delay = policy.GetDelayForAttempt(attemptNumber);

        // Assert
        delay.Should().Be(policy.MaxDelayMs);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(100)]
    [InlineData(10_000)]
    public void GetDelayForAttempt_AnyAttempt_IsNeverNegativeAndNeverExceedsCap(int attemptNumber)
    {
        // Arrange
        var policy = new WebhookRetryPolicy { InitialDelayMs = 500, BackoffMultiplier = 3.0, MaxDelayMs = 10_000 };

        // Act
        var delay = policy.GetDelayForAttempt(attemptNumber);

        // Assert
        delay.Should().BeGreaterThanOrEqualTo(0);
        delay.Should().BeLessThanOrEqualTo(policy.MaxDelayMs);
    }

    [Fact]
    public void GetDelayForAttempt_ZeroInitialDelayWithInfiniteGrowth_ReturnsZero()
    {
        // Arrange
        var policy = new WebhookRetryPolicy { InitialDelayMs = 0, BackoffMultiplier = 2.0 };

        // Act
        var delay = policy.GetDelayForAttempt(10_000);

        // Assert
        delay.Should().Be(0);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void GetDelayForAttempt_AttemptBelowOne_ThrowsArgumentOutOfRangeException(int attemptNumber)
    {
        // Arrange
        var policy = new WebhookRetryPolicy();

        // Act
        var act = () => policy.GetDelayForAttempt(attemptNumber);

        // Assert
        act.Should().Throw<ArgumentOutOfRangeException>().And.ParamName.Should().Be("attemptNumber");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void GetDelayForAttempt_WithRandomSourceAndInvalidAttempt_ThrowsArgumentOutOfRangeException(int attemptNumber)
    {
        // Arrange
        var policy = new WebhookRetryPolicy { UseJitter = true };

        // Act
        var act = () => policy.GetDelayForAttempt(attemptNumber, () => 0.5);

        // Assert
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void GetDelayForAttempt_NullRandomSource_ThrowsArgumentNullException()
    {
        // Arrange
        var policy = new WebhookRetryPolicy { UseJitter = true };

        // Act
        var act = () => policy.GetDelayForAttempt(1, null!);

        // Assert
        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void GetDelayForAttempt_JitterDisabled_ReturnsCapWithoutCallingRandomSource()
    {
        // Arrange
        var policy = new WebhookRetryPolicy { UseJitter = false };
        var sampled = false;

        // Act
        var delay = policy.GetDelayForAttempt(3, () => { sampled = true; return 0.0; });

        // Assert
        delay.Should().Be(4000);
        sampled.Should().BeFalse();
    }

    [Theory]
    [InlineData(0.0, 0)]
    [InlineData(0.5, 2000)]
    [InlineData(1.0, 4000)]
    public void GetDelayForAttempt_JitterEnabled_ScalesCapByRandomSample(double sample, int expectedDelayMs)
    {
        // Arrange
        var policy = new WebhookRetryPolicy { UseJitter = true };

        // Act
        var delay = policy.GetDelayForAttempt(3, () => sample);

        // Assert
        delay.Should().Be(expectedDelayMs);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(100)]
    [InlineData(10_000)]
    public void GetDelayForAttempt_JitterEnabled_StaysWithinZeroAndCap(int attemptNumber)
    {
        // Arrange
        var policy = new WebhookRetryPolicy { UseJitter = true };
        var random = new Random(42);
        var cap = policy.GetDelayForAttempt(attemptNumber, () => 1.0);

        // Act
        var delays = new int[1000];
        for (var i = 0; i < delays.Length; i++)
        {
            delays[i] = policy.GetDelayForAttempt(attemptNumber, random.NextDouble);
        }

        // Assert
        delays.Should().OnlyContain(d => d >= 0 && d <= cap);
    }

    [Fact]
    public void GetDelayForAttempt_JitterSampleOutOfRange_IsClampedToCap()
    {
        // Arrange
        var policy = new WebhookRetryPolicy { UseJitter = true };

        // Act
        var high = policy.GetDelayForAttempt(1, () => 5.0);
        var low = policy.GetDelayForAttempt(1, () => -5.0);

        // Assert
        high.Should().Be(1000);
        low.Should().Be(0);
    }

    [Fact]
    public void IsValid_DefaultRetryPolicy_ReturnsTrue()
    {
        // Arrange
        var configuration = new WebhookConfiguration { Enabled = true, Secret = "secret" };

        // Act
        var valid = configuration.IsValid();

        // Assert
        valid.Should().BeTrue();
    }

    [Theory]
    [InlineData(-1, 1000, 2.0, 60000, "MaxRetries")]
    [InlineData(3, -1, 2.0, 60000, "InitialDelayMs")]
    [InlineData(3, 1000, 0.5, 60000, "BackoffMultiplier")]
    [InlineData(3, 1000, double.NaN, 60000, "BackoffMultiplier")]
    [InlineData(3, 1000, 2.0, 500, "MaxDelayMs")]
    public void IsValid_InvalidRetryPolicy_ThrowsInvalidOperationException(
        int maxRetries,
        int initialDelayMs,
        double backoffMultiplier,
        int maxDelayMs,
        string expectedFragment)
    {
        // Arrange
        var configuration = new WebhookConfiguration
        {
            Enabled = true,
            Secret = "secret",
            RetryPolicy = new WebhookRetryPolicy
            {
                MaxRetries = maxRetries,
                InitialDelayMs = initialDelayMs,
                BackoffMultiplier = backoffMultiplier,
                MaxDelayMs = maxDelayMs,
            },
        };

        // Act
        var act = () => configuration.IsValid();

        // Assert
        act.Should().Throw<InvalidOperationException>().WithMessage($"*{expectedFragment}*");
    }
}
