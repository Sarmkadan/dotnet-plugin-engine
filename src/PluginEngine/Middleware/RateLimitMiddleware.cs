#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace PluginEngine.Middleware;

/// <summary>
/// Middleware for rate-limiting plugin operations.
/// Prevents resource exhaustion by limiting the number of operations per time window.
/// Uses a token bucket algorithm for fair rate limiting across plugins.
/// </summary>
public sealed class RateLimitMiddleware : IPluginMiddleware
{
    private readonly Dictionary<Guid, TokenBucket> _buckets = [];
    private readonly int _maxTokensPerSecond;
    private readonly int _windowSizeSeconds;
    private readonly object _lock = new();

    /// <summary>The default number of operations allowed per window.</summary>
    public const int DefaultMaxTokensPerSecond = 100;
    /// <summary>The default length of the rate-limit window, in seconds.</summary>
    public const int DefaultWindowSizeSeconds = 1;

    /// <summary>Initializes a new instance of the <see cref="RateLimitMiddleware"/> class.</summary>
    /// <param name="maxTokensPerSecond">The maximum number of operations allowed per window.</param>
    /// <param name="windowSizeSeconds">The length of the rate-limit window, in seconds.</param>
    public RateLimitMiddleware(int maxTokensPerSecond = DefaultMaxTokensPerSecond, int windowSizeSeconds = DefaultWindowSizeSeconds)
    {
        _maxTokensPerSecond = maxTokensPerSecond;
        _windowSizeSeconds = windowSizeSeconds;
    }

    /// <summary>
    /// Consumes a token for the plugin in the operation context and invokes the next delegate in the pipeline.
    /// </summary>
    /// <param name="context">The operation context. Its plugin determines the rate-limit bucket.</param>
    /// <param name="next">The next delegate in the pipeline.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="context"/> or <paramref name="next"/> is null.</exception>
    /// <exception cref="InvalidOperationException">Thrown when the plugin has exhausted its rate limit.</exception>
    public async Task InvokeAsync(PluginOperationContext context, PluginOperationDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        var bucket = GetOrCreateBucket(context.Plugin.Id);

        if (!bucket.TryAcquireToken(out var remainingTokens))
        {
            throw new InvalidOperationException(
                $"Rate limit exceeded for plugin {context.Plugin.Name}. " +
                $"Max {_maxTokensPerSecond} operations per {_windowSizeSeconds} second(s).");
        }

        context.Metadata["rate_limit_remaining"] = remainingTokens;

        await next(context);
    }

    private TokenBucket GetOrCreateBucket(Guid pluginId)
    {
        lock (_lock)
        {
            if (_buckets.TryGetValue(pluginId, out var bucket))
            {
                return bucket;
            }

            var newBucket = new TokenBucket(_maxTokensPerSecond, _windowSizeSeconds);
            _buckets[pluginId] = newBucket;
            return newBucket;
        }
    }

    /// <summary>
    /// Token bucket implementation for rate limiting.
    /// Refills tokens at a constant rate and enforces maximum capacity.
    /// </summary>
    private class TokenBucket
    {
        private readonly object _sync = new();
        private readonly int _capacity;
        private readonly double _refillRatePerSecond;
        private double _tokens;
        private long _lastRefillTimestamp;

        /// <summary>Initializes a new bucket that starts full.</summary>
        /// <param name="capacity">The maximum number of tokens the bucket can hold; also the number of tokens added per refill interval.</param>
        /// <param name="refillIntervalSeconds">The length of the refill interval, in seconds.</param>
        public TokenBucket(int capacity, int refillIntervalSeconds)
        {
            _capacity = capacity;
            _refillRatePerSecond = (double)capacity / refillIntervalSeconds;
            _tokens = capacity;
            _lastRefillTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
        }

        /// <summary>
        /// Refills the bucket and attempts to consume a single token. The whole operation runs under the bucket lock.
        /// </summary>
        /// <param name="remainingTokens">The number of whole tokens left after this call, whether or not one was consumed.</param>
        /// <returns><c>true</c> if a token was consumed; <c>false</c> if the bucket holds less than one token.</returns>
        public bool TryAcquireToken(out int remainingTokens)
        {
            lock (_sync)
            {
                Refill();

                var acquired = _tokens >= 1.0;
                if (acquired)
                {
                    _tokens -= 1.0;
                }

                remainingTokens = (int)Math.Floor(_tokens);
                return acquired;
            }
        }

        // Fractional tokens are kept as a double and the timestamp always advances, so progress
        // toward the next token is never discarded. Callers must hold _sync.
        private void Refill()
        {
            var now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (now == _lastRefillTimestamp)
            {
                return;
            }

            var elapsedSeconds = (now - _lastRefillTimestamp) / (double)System.Diagnostics.Stopwatch.Frequency;
            _lastRefillTimestamp = now;
            _tokens = Math.Min(_capacity, _tokens + elapsedSeconds * _refillRatePerSecond);
        }
    }
}

/// <summary>
/// Extension methods for registering rate limiting middleware.
/// </summary>
public static class RateLimitMiddlewareExtensions
{
    /// <summary>
    /// Adds rate limiting middleware to the plugin pipeline.
    /// </summary>
    /// <param name="pipeline">The pipeline to add the middleware to.</param>
    /// <param name="maxTokensPerSecond">The maximum number of operations allowed per window.</param>
    /// <param name="windowSizeSeconds">The length of the rate-limit window, in seconds.</param>
    /// <returns>The same pipeline instance, to allow chaining.</returns>
    public static PluginMiddlewarePipeline UseRateLimit(
        this PluginMiddlewarePipeline pipeline,
        int maxTokensPerSecond = RateLimitMiddleware.DefaultMaxTokensPerSecond,
        int windowSizeSeconds = RateLimitMiddleware.DefaultWindowSizeSeconds)
    {
        // One shared instance so every invocation draws from the same per-plugin buckets.
        var middleware = new RateLimitMiddleware(maxTokensPerSecond, windowSizeSeconds);

        return pipeline.Use(next => context => middleware.InvokeAsync(context, next));
    }
}
