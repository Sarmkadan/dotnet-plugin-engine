#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace PluginEngine.Integration;

/// <summary>
/// Outcome of verifying an incoming webhook request.
/// </summary>
/// <param name="Failure">The reason verification failed, or <see cref="WebhookVerificationFailure.None"/> when accepted.</param>
public sealed record WebhookVerificationResult(WebhookVerificationFailure Failure)
{
    /// <summary>
    /// A shared result for an accepted request.
    /// </summary>
    public static WebhookVerificationResult Accepted { get; } = new(WebhookVerificationFailure.None);

    /// <summary>
    /// Gets a value indicating whether the request passed every check.
    /// </summary>
    public bool IsValid => Failure == WebhookVerificationFailure.None;
}

/// <summary>
/// Reasons a webhook request can fail verification.
/// </summary>
public enum WebhookVerificationFailure
{
    /// <summary>
    /// The request was accepted.
    /// </summary>
    None = 0,

    /// <summary>
    /// No secret is configured, so signatures cannot be checked.
    /// </summary>
    NotConfigured,

    /// <summary>
    /// The body is longer than <see cref="WebhookConfiguration.MaxPayloadSizeBytes"/>.
    /// </summary>
    PayloadTooLarge,

    /// <summary>
    /// The timestamp header is missing or empty.
    /// </summary>
    MissingTimestamp,

    /// <summary>
    /// The timestamp is not a non-negative decimal Unix time in seconds.
    /// </summary>
    InvalidTimestamp,

    /// <summary>
    /// The timestamp differs from the current time by more than <see cref="WebhookConfiguration.TimestampTolerance"/>.
    /// </summary>
    TimestampOutOfTolerance,

    /// <summary>
    /// The signature header is missing or empty.
    /// </summary>
    MissingSignature,

    /// <summary>
    /// The signature header is not in the <c>sha256=&lt;64 hex characters&gt;</c> format.
    /// </summary>
    MalformedSignature,

    /// <summary>
    /// The signature does not match the timestamp and body under the configured secret.
    /// </summary>
    SignatureMismatch,
}
