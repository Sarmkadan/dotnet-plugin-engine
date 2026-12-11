#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace PluginEngine.Configuration;

/// <summary>
/// Configuration for webhook support in the plugin engine.
/// Manages incoming webhooks from external systems and registries.
/// </summary>
public sealed class WebhookConfiguration
{
    /// <summary>
    /// Default maximum payload size in bytes (1MB).
    /// </summary>
    public const int DefaultMaxPayloadSizeBytes = 1048576;

    /// <summary>
    /// Default endpoint path for webhooks.
    /// </summary>
    public const string DefaultEndpointPath = "/webhooks/plugins";

    /// <summary>
    /// Default processing timeout in milliseconds (30 seconds).
    /// </summary>
    public const int DefaultProcessingTimeoutMs = 30000;

    /// <summary>
    /// Minimum allowed payload size in bytes (1KB).
    /// </summary>
    public const int MinPayloadSizeBytes = 1024;

    /// <summary>
    /// Enables webhook support.
    /// </summary>
    public bool Enabled { get; set; } = false;

    /// <summary>
    /// Secret key for webhook signature verification.
    /// </summary>
    public string? Secret { get; set; }

    /// <summary>
    /// Maximum allowed payload size in bytes.
    /// </summary>
    public int MaxPayloadSizeBytes { get; set; } = DefaultMaxPayloadSizeBytes;

    /// <summary>
    /// Maximum difference between a webhook timestamp and the current time, in either direction.
    /// A negative value rejects every timestamp.
    /// </summary>
    public TimeSpan TimestampTolerance { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// HTTP endpoint path for receiving webhooks.
    /// </summary>
    public string EndpointPath { get; set; } = DefaultEndpointPath;

    /// <summary>
    /// Timeout for webhook processing in milliseconds.
    /// </summary>
    public int ProcessingTimeoutMs { get; set; } = DefaultProcessingTimeoutMs;

    /// <summary>
    /// Retry policy for failed webhook processing.
    /// </summary>
    public WebhookRetryPolicy RetryPolicy { get; set; } = new();

    /// <summary>
    /// Webhook event filters (process only specific event types).
    /// </summary>
    public List<string> EventFilters { get; set; } = [];

    /// <summary>
    /// Enables detailed webhook logging.
    /// </summary>
    public bool EnableDetailedLogging { get; set; } = false;

    /// <summary>
    /// Validates the webhook configuration for correctness.
    /// </summary>
    public bool IsValid()
    {
        if (!Enabled)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(Secret))
        {
            throw new InvalidOperationException("Webhook secret is required when webhooks are enabled");
        }

        if (MaxPayloadSizeBytes < MinPayloadSizeBytes)
        {
            throw new InvalidOperationException("MaxPayloadSizeBytes must be at least 1KB");
        }

        if (RetryPolicy.MaxRetries < 0)
        {
            throw new InvalidOperationException("RetryPolicy.MaxRetries must not be negative");
        }

        if (RetryPolicy.InitialDelayMs < 0)
        {
            throw new InvalidOperationException("RetryPolicy.InitialDelayMs must not be negative");
        }

        if (double.IsNaN(RetryPolicy.BackoffMultiplier) || RetryPolicy.BackoffMultiplier < 1)
        {
            throw new InvalidOperationException("RetryPolicy.BackoffMultiplier must be at least 1");
        }

        if (RetryPolicy.MaxDelayMs < RetryPolicy.InitialDelayMs)
        {
            throw new InvalidOperationException("RetryPolicy.MaxDelayMs must be at least InitialDelayMs");
        }

        return true;
    }

    /// <summary>
    /// Returns a string representation of the webhook configuration.
    /// </summary>
    /// <returns>URL, enabled status, and event count.</returns>
    public override string ToString()
    {
        return $"WebhookConfiguration: URL={EndpointPath}, Enabled={Enabled}, EventCount={EventFilters.Count}";
    }
}

/// <summary>
/// Retry policy configuration for webhook processing failures.
/// </summary>
public sealed class WebhookRetryPolicy
{
    /// <summary>
    /// Default maximum number of retry attempts.
    /// </summary>
    public const int DefaultMaxRetries = 3;

    /// <summary>
    /// Default initial delay in milliseconds before first retry.
    /// </summary>
    public const int DefaultInitialDelayMs = 1000;

    /// <summary>
    /// Default multiplier for exponential backoff.
    /// </summary>
    public const double DefaultBackoffMultiplier = 2.0;

    /// <summary>
    /// Default maximum delay in milliseconds between retries.
    /// </summary>
    public const int DefaultMaxDelayMs = 60000;

    /// <summary>
    /// Aggressive retry policy maximum number of retry attempts.
    /// </summary>
    public const int AggressiveMaxRetries = 5;

    /// <summary>
    /// Aggressive retry policy initial delay in milliseconds before first retry.
    /// </summary>
    public const int AggressiveInitialDelayMs = 500;

    /// <summary>
    /// Aggressive retry policy multiplier for exponential backoff.
    /// </summary>
    public const double AggressiveBackoffMultiplier = 1.5;

    /// <summary>
    /// Maximum number of retry attempts.
    /// </summary>
    public int MaxRetries { get; set; } = DefaultMaxRetries;

    /// <summary>
    /// Initial delay in milliseconds before first retry.
    /// </summary>
    public int InitialDelayMs { get; set; } = DefaultInitialDelayMs;

    /// <summary>
    /// Multiplier for exponential backoff.
    /// </summary>
    public double BackoffMultiplier { get; set; } = DefaultBackoffMultiplier;

    /// <summary>
    /// Maximum delay in milliseconds between retries.
    /// </summary>
    public int MaxDelayMs { get; set; } = DefaultMaxDelayMs;

    /// <summary>
    /// When <see langword="true"/>, <see cref="GetDelayForAttempt(int, Func{double})"/> returns a random delay
    /// in [0, capped delay] (full jitter) instead of the capped exponential delay itself.
    /// </summary>
    public bool UseJitter { get; set; } = false;

    /// <summary>
    /// Calculates the capped exponential delay for the specified retry attempt, or a random delay in
    /// [0, that cap] when <see cref="UseJitter"/> is <see langword="true"/>.
    /// </summary>
    /// <param name="attemptNumber">The 1-based retry attempt number.</param>
    /// <returns>The delay in milliseconds. Never negative and never greater than <see cref="MaxDelayMs"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="attemptNumber"/> is less than 1.</exception>
    public int GetDelayForAttempt(int attemptNumber)
    {
        return GetDelayForAttempt(attemptNumber, Random.Shared.NextDouble);
    }

    /// <summary>
    /// Calculates the delay for the specified retry attempt, drawing jitter samples from <paramref name="randomSource"/>.
    /// </summary>
    /// <param name="attemptNumber">The 1-based retry attempt number.</param>
    /// <param name="randomSource">
    /// Returns a value in [0, 1] used to scale the cap when <see cref="UseJitter"/> is <see langword="true"/>.
    /// Values outside [0, 1] are clamped. Not called when jitter is disabled.
    /// </param>
    /// <returns>The delay in milliseconds. Never negative and never greater than <see cref="MaxDelayMs"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="attemptNumber"/> is less than 1.</exception>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="randomSource"/> is <see langword="null"/>.</exception>
    public int GetDelayForAttempt(int attemptNumber, Func<double> randomSource)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(attemptNumber, 1);
        ArgumentNullException.ThrowIfNull(randomSource);

        // Compute in double so large attempt numbers saturate to infinity instead of overflowing an int cast.
        // NaN arises only when InitialDelayMs is 0 and the power is infinite; treat it as no delay.
        var exponential = InitialDelayMs * Math.Pow(BackoffMultiplier, attemptNumber - 1);
        var cap = double.IsNaN(exponential) ? 0d : Math.Min(exponential, MaxDelayMs);

        if (!UseJitter)
        {
            return (int)cap;
        }

        var sample = Math.Clamp(randomSource(), 0d, 1d);
        return (int)(cap * sample);
    }

    /// <summary>
    /// Returns a string representation of the webhook retry policy.
    /// </summary>
    /// <returns>Max attempts, delay, and backoff multiplier.</returns>
    public override string ToString()
    {
        return $"WebhookRetryPolicy: MaxAttempts={MaxRetries}, InitialDelayMs={InitialDelayMs}, BackoffMultiplier={BackoffMultiplier}";
    }
}

/// <summary>
/// Extension methods for webhook configuration.
/// </summary>
public static class WebhookConfigurationExtensions
{
    /// <summary>
    /// Adds webhook configuration to services.
    /// </summary>
    public static IServiceCollection AddWebhookSupport(
        this IServiceCollection services,
        Action<WebhookConfiguration>? configure = null)
    {
        var config = new WebhookConfiguration();
        configure?.Invoke(config);

        if (config.IsValid())
        {
            services.AddSingleton(config);
            services.AddSingleton<WebhookVerifier>();
        }

        return services;
    }

    /// <summary>
    /// Checks whether an event type passes the configured event filters.
    /// </summary>
    /// <param name="config">The webhook configuration holding <see cref="WebhookConfiguration.EventFilters"/>.</param>
    /// <param name="eventType">The event type to check. Matched ordinally and case-sensitively.</param>
    /// <returns>
    /// <see langword="true"/> when no filters are configured or <paramref name="eventType"/> is listed; otherwise <see langword="false"/>.
    /// </returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="config"/> or <paramref name="eventType"/> is <see langword="null"/>.</exception>
    public static bool IsEventAllowed(this WebhookConfiguration config, string eventType)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(eventType);

        if (config.EventFilters.Count == 0)
        {
            return true;
        }

        return config.EventFilters.Exists(filter => string.Equals(filter, eventType, StringComparison.Ordinal));
    }

    /// <summary>
    /// Configures webhook events to process.
    /// </summary>
    /// <param name="config">The webhook configuration to update.</param>
    /// <param name="eventTypes">The event types to process.</param>
    /// <returns>The same configuration instance for chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="config"/> is <see langword="null"/>.</exception>
    public static WebhookConfiguration WithEventFilters(
        this WebhookConfiguration config,
        params string[] eventTypes)
    {
        ArgumentNullException.ThrowIfNull(config);

        config.EventFilters.Clear();
        config.EventFilters.AddRange(eventTypes);
        return config;
    }

    /// <summary>
    /// Enables all standard plugin webhook events.
    /// </summary>
    /// <param name="config">The webhook configuration to update.</param>
    /// <returns>The same configuration instance for chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="config"/> is <see langword="null"/>.</exception>
    public static WebhookConfiguration WithAllEvents(this WebhookConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(config);

        return config.WithEventFilters(
            "plugin.created",
            "plugin.updated",
            "plugin.deleted",
            "plugin.security_patch");
    }

    /// <summary>
    /// Configures aggressive retry policy for reliability.
    /// </summary>
    /// <param name="config">The webhook configuration to update.</param>
    /// <returns>The same configuration instance for chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="config"/> is <see langword="null"/>.</exception>
    public static WebhookConfiguration WithAggressiveRetry(this WebhookConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(config);

        config.RetryPolicy.MaxRetries = WebhookRetryPolicy.AggressiveMaxRetries;
        config.RetryPolicy.InitialDelayMs = WebhookRetryPolicy.AggressiveInitialDelayMs;
        config.RetryPolicy.BackoffMultiplier = WebhookRetryPolicy.AggressiveBackoffMultiplier;
        return config;
    }
}
