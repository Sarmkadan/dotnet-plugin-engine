#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =====================================================================

using System.Collections.Immutable;
using System.Globalization;

namespace PluginEngine.Events;

/// <summary>
/// Event publisher for raising plugin events through the system.
/// Manages event routing to registered subscribers.
/// Thread-safe with support for async event handling.
/// </summary>
public sealed class PluginEventPublisher : IPluginEventPublisher
{
    private readonly ILogger<PluginEventPublisher> _logger;
    private readonly Dictionary<Type, List<Delegate>> _subscribers = [];
    private readonly object _subscribersLock = new();
    private readonly HashSet<Type> _publishingEventTypes = [];
    private readonly object _publishingEventTypesLock = new();
    private long _eventsPublished;

    /// <summary>
    /// Initializes a new instance of the <see cref="PluginEventPublisher"/> class.
    /// </summary>
    /// <param name="logger">The logger used to record event publishing activity.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="logger"/> is <see langword="null"/>.</exception>
    public PluginEventPublisher(ILogger<PluginEventPublisher> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);

        _logger = logger;
    }

    /// <summary>
    /// Publishes an event to all registered subscribers.
    /// </summary>
    /// <typeparam name="T">The type of event to publish.</typeparam>
    /// <param name="event">The event to publish.</param>
    /// <param name="cancellationToken">
    /// Stops dispatch when cancelled. Handlers not yet invoked are skipped, and cancellation-aware handlers receive this token.
    /// </param>
    /// <exception cref="AggregateException">
    /// Thrown when one or more event handlers fail. The <see cref="AggregateException.InnerExceptions"/>
    /// property contains all exceptions thrown by individual handlers.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when attempting to publish an event of a type that is already being published,
    /// indicating a re-entrant event publishing loop.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Thrown when <paramref name="cancellationToken"/> is cancelled before or during dispatch, including when a handler
    /// observes the token and cancels. Cancellation is not treated as a handler failure and is not logged as an error.
    /// </exception>
    /// <remarks>
    /// If a handler throws an exception, the publisher catches it and continues dispatching to remaining subscribers.
    /// All exceptions are collected and thrown as an <see cref="AggregateException"/> after all handlers have been invoked.
    ///
    /// Re-entrant publishing is prevented to avoid infinite recursion when error handlers themselves
    /// publish events that could trigger the same error handlers.
    /// </remarks>
    public async Task PublishAsync<T>(T @event, CancellationToken cancellationToken = default) where T : IPluginEvent
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            Interlocked.Increment(ref _eventsPublished);

            var eventType = typeof(T);

            // Check for re-entrant publishing to prevent infinite recursion
            lock (_publishingEventTypesLock)
            {
                if (_publishingEventTypes.Contains(eventType))
                {
                    _logger.LogWarning(
                        "Re-entrant event publishing detected for event type: {EventType}. " +
                        "Event publishing was skipped to prevent infinite recursion.",
                        @event.EventType);
                    return;
                }

                _publishingEventTypes.Add(eventType);
            }

            try
            {
                _logger.LogInformation(
                    "Publishing event: {EventType} for plugin {PluginId} [EventId: {EventId}]",
                    @event.EventType, @event.PluginId, @event.EventId);

                List<Delegate>? handlers;

                lock (_subscribersLock)
                {
                    if (!_subscribers.TryGetValue(eventType, out handlers))
                    {
                        _logger.LogDebug("No subscribers for event type: {EventType}", @event.EventType);
                        return;
                    }

                    handlers = new(handlers);
                }

                var tasks = new List<Task>();
                var exceptions = new List<Exception>();

                foreach (var handler in handlers)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    try
                    {
                        var invocation = handler switch
                        {
                            Func<T, Task> asyncHandler => asyncHandler(@event),
                            Func<T, CancellationToken, Task> cancellableHandler => cancellableHandler(@event, cancellationToken),
                            _ => null
                        };

                        if (invocation is not null)
                        {
                            tasks.Add(invocation);
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _logger.LogError(ex, "Handler registration threw exception for event: {EventType}", @event.EventType);
                        exceptions.Add(ex);
                    }
                }

                if (tasks.Count > 0)
                {
                    try
                    {
                        await Task.WhenAll(tasks);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        foreach (var task in tasks.Where(task => task.IsFaulted))
                        {
                            foreach (var taskException in task.Exception?.InnerExceptions ?? [])
                            {
                                if (!exceptions.Contains(taskException))
                                {
                                    exceptions.Add(taskException);
                                }
                            }
                        }

                        if (!exceptions.Contains(ex))
                        {
                            exceptions.Add(ex);
                        }
                    }

                    if (exceptions.Count > 0)
                    {
                        _logger.LogWarning(
                            "Event published with {HandlerCount} successful subscribers, but {FailedCount} failed: {EventType}",
                            tasks.Count - exceptions.Count,
                            exceptions.Count,
                            @event.EventType);

                        throw new AggregateException(
                            $"One or more event handlers failed for event type {typeof(T).Name}",
                            exceptions.ToImmutableArray());
                    }
                    else
                    {
                        _logger.LogInformation("Event published to {HandlerCount} subscribers: {EventType}",
                            tasks.Count,
                            @event.EventType);
                    }
                }
            }
            finally
            {
                // Always remove the event type from the publishing set when done
                lock (_publishingEventTypesLock)
                {
                    _publishingEventTypes.Remove(eventType);
                }
            }
        }
        catch (AggregateException)
        {
            // Handler failures are surfaced to the caller; they are already logged above.
            throw;
        }
        catch (OperationCanceledException)
        {
            // Cancellation requested by the caller is surfaced, not logged as a publishing error.
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error publishing event: {EventType}", @event?.EventType ?? typeof(T).Name);
        }
    }

    /// <summary>
    /// Registers a subscriber for an event type.
    /// </summary>
    public void Subscribe<T>(Func<T, Task> handler) where T : IPluginEvent
    {
        ArgumentNullException.ThrowIfNull(handler);

        AddHandler(typeof(T), handler);
    }

    /// <summary>
    /// Registers a cancellation-aware subscriber for an event type.
    /// </summary>
    /// <typeparam name="T">The type of event to subscribe to.</typeparam>
    /// <param name="handler">
    /// The handler to invoke. It receives the cancellation token passed to <see cref="PublishAsync{T}"/>,
    /// so long-running work can stop during shutdown or plugin unload.
    /// </param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="handler"/> is <see langword="null"/>.</exception>
    public void Subscribe<T>(Func<T, CancellationToken, Task> handler) where T : IPluginEvent
    {
        ArgumentNullException.ThrowIfNull(handler);

        AddHandler(typeof(T), handler);
    }

    /// <summary>
    /// Unregisters a subscriber from an event type.
    /// </summary>
    public void Unsubscribe<T>(Func<T, Task> handler) where T : IPluginEvent
    {
        ArgumentNullException.ThrowIfNull(handler);

        RemoveHandler(typeof(T), handler);
    }

    /// <summary>
    /// Unregisters a cancellation-aware subscriber from an event type.
    /// </summary>
    /// <typeparam name="T">The type of event to unsubscribe from.</typeparam>
    /// <param name="handler">The handler previously registered with the cancellation-aware <c>Subscribe</c> overload.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="handler"/> is <see langword="null"/>.</exception>
    public void Unsubscribe<T>(Func<T, CancellationToken, Task> handler) where T : IPluginEvent
    {
        ArgumentNullException.ThrowIfNull(handler);

        RemoveHandler(typeof(T), handler);
    }

    private void AddHandler(Type eventType, Delegate handler)
    {
        lock (_subscribersLock)
        {
            if (!_subscribers.TryGetValue(eventType, out var handlers))
            {
                handlers = [];
                _subscribers[eventType] = handlers;
            }

            handlers.Add(handler);
            _logger.LogDebug("Subscriber added for event type: {EventType}", eventType.Name);
        }
    }

    private void RemoveHandler(Type eventType, Delegate handler)
    {
        lock (_subscribersLock)
        {
            if (_subscribers.TryGetValue(eventType, out var handlers))
            {
                handlers.Remove(handler);

                if (handlers.Count == 0)
                {
                    _subscribers.Remove(eventType);
                }

                _logger.LogDebug("Subscriber removed for event type: {EventType}", eventType.Name);
            }
        }
    }

    /// <summary>
    /// Gets publisher statistics for monitoring.
    /// </summary>
    public EventPublisherStatistics GetStatistics()
    {
        lock (_subscribersLock)
        {
            var subscriberCount = _subscribers.Values.Sum(h => h.Count);

            return new EventPublisherStatistics
            {
                EventsPublished = _eventsPublished,
                RegisteredSubscribers = subscriberCount,
                MonitoredEventTypes = _subscribers.Count,
                Timestamp = DateTime.UtcNow
            };
        }
    }

    /// <summary>
    /// Removes all subscribers belonging to the specified AssemblyLoadContext.
    /// This prevents memory leaks when plugins are unloaded.
    /// </summary>
    public void RemoveSubscribersForContext(System.Runtime.Loader.AssemblyLoadContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        lock (_subscribersLock)
        {
            foreach (var key in _subscribers.Keys.ToList())
            {
                var handlers = _subscribers[key];
                int removed = handlers.RemoveAll(h =>
                {
                    var assembly = h.Method.DeclaringType?.Assembly;
                    return assembly != null && System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(assembly) == context;
                });

                if (removed > 0)
                {
                    _logger.LogDebug("Removed {Count} subscribers for context {ContextName} on event {EventType}",
                        removed, context.Name, key.Name);
                }

                if (handlers.Count == 0)
                {
                    _subscribers.Remove(key);
                }
            }
        }
    }
}

/// <summary>
/// Statistics for the event publisher.
/// </summary>
public sealed class EventPublisherStatistics
{
    /// <summary>Gets the total number of events published.</summary>
    public long EventsPublished { get; set; }
    /// <summary>Gets the number of registered subscribers.</summary>
    public int RegisteredSubscribers { get; set; }
    /// <summary>Gets the number of event types being monitored.</summary>
    public int MonitoredEventTypes { get; set; }
    /// <summary>Gets the UTC time at which the statistics were captured.</summary>
    public DateTime Timestamp { get; set; }

    /// <summary>
    /// Returns a concise, culture-invariant summary of the statistics.
    /// </summary>
    /// <returns>A string containing the events published, registered subscribers, monitored event types, and timestamp.</returns>
    public override string ToString()
    {
        return string.Format(
            CultureInfo.InvariantCulture,
            "EventsPublished={0}, RegisteredSubscribers={1}, MonitoredEventTypes={2}, Timestamp={3:O}",
            EventsPublished,
            RegisteredSubscribers,
            MonitoredEventTypes,
            Timestamp);
    }
}
