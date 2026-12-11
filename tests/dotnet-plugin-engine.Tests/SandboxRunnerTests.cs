#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PluginEngine.Configuration;
using PluginEngine.Services.Implementations;
using Xunit;

namespace PluginEngine.Tests;

/// <summary>
/// Tests for <see cref="SandboxRunner"/>, covering both <c>ExecuteAsync</c> overloads,
/// timeout and cancellation classification, and the memory limit check.
/// </summary>
public sealed class SandboxRunnerTests
{
    private static SandboxRunner CreateRunner(int operationTimeoutMs = 5000, int maxConcurrentPluginLoads = 4) =>
        new(
            NullLogger<SandboxRunner>.Instance,
            Options.Create(new PluginEngineOptions
            {
                OperationTimeoutMs = operationTimeoutMs,
                MaxConcurrentPluginLoads = maxConcurrentPluginLoads
            }));

    [Fact]
    public async Task ExecuteAsync_ReturnsSuccessWithElapsed_WhenActionCompletes()
    {
        // Arrange
        var runner = CreateRunner();
        var pluginId = Guid.NewGuid();

        // Act
        var result = await runner.ExecuteAsync(pluginId, ct => Task.Delay(10, ct));

        // Assert
        result.PluginId.Should().Be(pluginId);
        result.Outcome.Should().Be(SandboxOutcome.Success);
        result.Elapsed.Should().BeGreaterThan(TimeSpan.Zero);
        result.Exception.Should().BeNull();
    }

    [Fact]
    public async Task ExecuteAsync_ReturnsTimedOut_WhenActionAwaitsTokenPastTimeout()
    {
        // Arrange
        var runner = CreateRunner(operationTimeoutMs: 50);

        // Act
        var result = await runner.ExecuteAsync(Guid.NewGuid(), ct => Task.Delay(Timeout.Infinite, ct));

        // Assert
        result.Outcome.Should().Be(SandboxOutcome.TimedOut);
        result.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
        result.Exception.Should().BeNull();
    }

    [Fact]
    public async Task ExecuteAsync_ReturnsFaultedWithCancellation_WhenCallerTokenCancelledBeforeRun()
    {
        // Arrange
        var runner = CreateRunner(operationTimeoutMs: 5000);
        using var callerCts = new CancellationTokenSource();
        callerCts.Cancel();

        // Act
        var result = await runner.ExecuteAsync(Guid.NewGuid(), ct => Task.Delay(Timeout.Infinite, ct), callerCts.Token);

        // Assert
        // The timeout filter requires the caller token to be NOT cancelled, so a caller cancellation
        // is reported as Faulted with an OperationCanceledException, never as TimedOut.
        result.Outcome.Should().Be(SandboxOutcome.Faulted);
        result.Outcome.Should().NotBe(SandboxOutcome.TimedOut);
        result.Exception.Should().BeAssignableTo<OperationCanceledException>();
    }

    [Fact]
    public async Task ExecuteAsync_ReturnsFaultedWithCancellation_WhenCallerTokenCancelledDuringRun()
    {
        // Arrange
        var runner = CreateRunner(operationTimeoutMs: 10_000);
        using var callerCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(20));

        // Act
        var result = await runner.ExecuteAsync(Guid.NewGuid(), ct => Task.Delay(Timeout.Infinite, ct), callerCts.Token);

        // Assert
        // Same documented behaviour as the pre-cancelled case: caller cancellation is not TimedOut.
        result.Outcome.Should().Be(SandboxOutcome.Faulted);
        result.Outcome.Should().NotBe(SandboxOutcome.TimedOut);
        result.Exception.Should().BeAssignableTo<OperationCanceledException>();
    }

    [Fact]
    public async Task ExecuteAsync_ReturnsFaultedWithException_WhenActionThrowsInvalidOperationException()
    {
        // Arrange
        var runner = CreateRunner();
        var expected = new InvalidOperationException("plugin failure");

        // Act
        var result = await runner.ExecuteAsync(Guid.NewGuid(), async ct =>
        {
            await Task.Yield();
            throw expected;
        });

        // Assert
        result.Outcome.Should().Be(SandboxOutcome.Faulted);
        result.Exception.Should().BeSameAs(expected);
    }

    [Fact]
    public async Task ExecuteAsync_ReportsSuccess_WhenActionIgnoresTokenAndRunsPastTimeout()
    {
        // Arrange
        // Limitation: the sandbox cannot forcibly abort code that ignores its CancellationToken.
        // The timeout only signals the token; the call still returns Success once the action finishes.
        var runner = CreateRunner(operationTimeoutMs: 50);

        // Act
        var result = await runner.ExecuteAsync(Guid.NewGuid(), async _ => await Task.Delay(200));

        // Assert
        result.Outcome.Should().Be(SandboxOutcome.Success);
        result.Elapsed.Should().BeGreaterThan(TimeSpan.FromMilliseconds(50));
    }

    [Fact]
    public async Task ExecuteAsyncGeneric_ReturnsValue_WhenFuncCompletes()
    {
        // Arrange
        var runner = CreateRunner();
        var pluginId = Guid.NewGuid();

        // Act
        var result = await runner.ExecuteAsync(pluginId, async ct =>
        {
            await Task.Delay(5, ct);
            return 42;
        });

        // Assert
        result.PluginId.Should().Be(pluginId);
        result.Outcome.Should().Be(SandboxOutcome.Success);
        result.Value.Should().Be(42);
        result.Elapsed.Should().BeGreaterThan(TimeSpan.Zero);
    }

    [Fact]
    public async Task ExecuteAsyncGeneric_ReturnsTimedOutWithoutValue_WhenFuncAwaitsTokenPastTimeout()
    {
        // Arrange
        var runner = CreateRunner(operationTimeoutMs: 50);

        // Act
        var result = await runner.ExecuteAsync(Guid.NewGuid(), async ct =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return 1;
        });

        // Assert
        result.Outcome.Should().Be(SandboxOutcome.TimedOut);
        result.Value.Should().Be(default(int));
        result.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ExecuteAsyncGeneric_ReturnsFaultedWithException_WhenFuncThrowsInvalidOperationException()
    {
        // Arrange
        var runner = CreateRunner();
        var expected = new InvalidOperationException("plugin failure");

        // Act
        var result = await runner.ExecuteAsync<int>(Guid.NewGuid(), async ct =>
        {
            await Task.Yield();
            throw expected;
        });

        // Assert
        result.Outcome.Should().Be(SandboxOutcome.Faulted);
        result.Exception.Should().BeSameAs(expected);
        result.Value.Should().Be(default(int));
    }

    [Fact]
    public async Task ExecuteAsyncGeneric_ReturnsFaultedWithCancellation_WhenCallerTokenCancelledBeforeRun()
    {
        // Arrange
        var runner = CreateRunner(operationTimeoutMs: 5000);
        using var callerCts = new CancellationTokenSource();
        callerCts.Cancel();

        // Act
        var result = await runner.ExecuteAsync(Guid.NewGuid(), async ct =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return 1;
        }, callerCts.Token);

        // Assert
        result.Outcome.Should().Be(SandboxOutcome.Faulted);
        result.Outcome.Should().NotBe(SandboxOutcome.TimedOut);
        result.Exception.Should().BeAssignableTo<OperationCanceledException>();
    }

    [Fact]
    public void IsMemoryWithinLimits_ReturnsTrue_WhenMaxConcurrentPluginLoadsIsZero()
    {
        // Arrange
        var runner = CreateRunner(maxConcurrentPluginLoads: 0);

        // Act
        var result = runner.IsMemoryWithinLimits();

        // Assert
        result.Should().BeTrue();
    }
}
