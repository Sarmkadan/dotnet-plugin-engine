#nullable enable
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using PluginEngine.Events;
using Xunit;

/// <summary>
/// Tests for cancellation support in <see cref="PluginEventPublisher"/> and <see cref="PluginEventPublisherExtensions.PublishBatchAsync{T}"/>.
/// </summary>
public sealed class PluginEventPublisherCancellationTests
{
    private readonly PluginEventPublisher _sut;

    /// <summary>
    /// Initializes a new instance of the <see cref="PluginEventPublisherCancellationTests"/> class.
    /// </summary>
    public PluginEventPublisherCancellationTests()
    {
        _sut = new PluginEventPublisher(new Mock<ILogger<PluginEventPublisher>>().Object);
    }

    /// <summary>
    /// Creates a new <see cref="PluginLoadedEvent"/> instance.
    /// </summary>
    /// <returns>A new <see cref="PluginLoadedEvent"/> instance.</returns>
    private static PluginLoadedEvent MakeLoadedEvent() => new()
    {
        PluginId = Guid.NewGuid(),
        PluginName = "TestPlugin",
        Version = "1.0.0"
    };

    [Fact]
    public async Task PublishAsync_WithAlreadyCancelledToken_ThrowsAndInvokesNoHandlers()
    {
        // Arrange
        var invocations = 0;
        _sut.Subscribe<PluginLoadedEvent>(_ =>
        {
            invocations++;
            return Task.CompletedTask;
        });
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        // Act
        var act = () => _sut.PublishAsync(MakeLoadedEvent(), cts.Token);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        invocations.Should().Be(0);
    }

    [Fact]
    public async Task PublishAsync_CancelledWhileCancellationAwareHandlerRuns_ThrowsOperationCanceledException()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        var handlerStarted = new TaskCompletionSource();
        _sut.Subscribe<PluginLoadedEvent>(async (_, ct) =>
        {
            handlerStarted.SetResult();
            await Task.Delay(TimeSpan.FromSeconds(30), ct);
        });

        // Act
        var publish = _sut.PublishAsync(MakeLoadedEvent(), cts.Token);
        await handlerStarted.Task;
        await cts.CancelAsync();

        // Assert
        var act = () => publish;
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task PublishAsync_CancellationAwareHandler_ReceivesPublishingToken()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        var received = CancellationToken.None;
        _sut.Subscribe<PluginLoadedEvent>((_, ct) =>
        {
            received = ct;
            return Task.CompletedTask;
        });

        // Act
        await _sut.PublishAsync(MakeLoadedEvent(), cts.Token);

        // Assert
        Assert.Equal(cts.Token, received);
    }

    [Fact]
    public async Task PublishAsync_CancelledByEarlierHandler_SkipsRemainingHandlers()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        var secondHandlerInvoked = false;
        _sut.Subscribe<PluginLoadedEvent>((_, _) =>
        {
            cts.Cancel();
            return Task.CompletedTask;
        });
        _sut.Subscribe<PluginLoadedEvent>(_ =>
        {
            secondHandlerInvoked = true;
            return Task.CompletedTask;
        });

        // Act
        var act = () => _sut.PublishAsync(MakeLoadedEvent(), cts.Token);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        secondHandlerInvoked.Should().BeFalse();
    }

    [Fact]
    public async Task PublishAsync_AfterHandlerCancelsDispatch_DeliversNextEventOfSameType()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        var invocations = 0;
        _sut.Subscribe<PluginLoadedEvent>((_, ct) =>
        {
            invocations++;
            if (invocations == 1)
            {
                cts.Cancel();
                ct.ThrowIfCancellationRequested();
            }

            return Task.CompletedTask;
        });
        var cancelled = () => _sut.PublishAsync(MakeLoadedEvent(), cts.Token);
        await cancelled.Should().ThrowAsync<OperationCanceledException>();

        // Act
        await _sut.PublishAsync(MakeLoadedEvent());

        // Assert
        invocations.Should().Be(2);
    }

    [Fact]
    public async Task PublishBatchAsync_CancelledMidBatch_StopsDispatchingRemainingEvents()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        var dispatched = 0;
        _sut.Subscribe<PluginLoadedEvent>(_ =>
        {
            if (++dispatched == 2)
            {
                cts.Cancel();
            }

            return Task.CompletedTask;
        });
        var events = Enumerable.Range(0, 5).Select(_ => MakeLoadedEvent()).ToList();

        // Act
        var act = () => _sut.PublishBatchAsync(events, cts.Token);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        dispatched.Should().Be(2);
    }
}
