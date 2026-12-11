#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Security.Cryptography;

namespace PluginEngine.Integration;

/// <summary>
/// Verifies the timestamp and HMAC-SHA256 signature of incoming webhook requests.
/// The signed message is the timestamp header value, a '.', and the raw request body.
/// The signature header carries the lowercase or uppercase hex digest prefixed with <c>sha256=</c>.
/// </summary>
public sealed class WebhookVerifier
{
    private const string SignaturePrefix = "sha256=";
    private const int HashLengthBytes = 32;

    // 9999-12-31T23:59:59Z, the last Unix second DateTimeOffset can represent.
    private const long MaxUnixTimestampSeconds = 253402300799;

    private readonly WebhookConfiguration _configuration;

    /// <summary>
    /// Initializes a new instance of the <see cref="WebhookVerifier"/> class.
    /// </summary>
    /// <param name="configuration">The webhook configuration supplying the secret, payload limit and timestamp tolerance. Read on every call.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="configuration"/> is <see langword="null"/>.</exception>
    public WebhookVerifier(WebhookConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        _configuration = configuration;
    }

    /// <summary>
    /// Checks payload size, timestamp freshness and the signature of a webhook request.
    /// Checks run in order and stop at the first failure. The result never includes the secret, the signature or the body.
    /// </summary>
    /// <param name="body">The raw request body exactly as received.</param>
    /// <param name="signatureHeader">The signature header value, for example <c>sha256=&lt;hex&gt;</c>. May be <see langword="null"/>.</param>
    /// <param name="timestampHeader">The timestamp header value as sent, in Unix seconds. It is signed verbatim. May be <see langword="null"/>.</param>
    /// <param name="now">The time to compare the timestamp against.</param>
    /// <returns>An accepted result, or a result carrying the first failure found.</returns>
    public WebhookVerificationResult Verify(
        ReadOnlySpan<byte> body,
        string? signatureHeader,
        string? timestampHeader,
        DateTimeOffset now)
    {
        var secret = _configuration.Secret;
        if (string.IsNullOrEmpty(secret))
        {
            return Fail(WebhookVerificationFailure.NotConfigured);
        }

        if (body.Length > _configuration.MaxPayloadSizeBytes)
        {
            return Fail(WebhookVerificationFailure.PayloadTooLarge);
        }

        if (string.IsNullOrEmpty(timestampHeader))
        {
            return Fail(WebhookVerificationFailure.MissingTimestamp);
        }

        if (!long.TryParse(timestampHeader, NumberStyles.None, CultureInfo.InvariantCulture, out var timestamp)
            || timestamp < 0
            || timestamp > MaxUnixTimestampSeconds)
        {
            return Fail(WebhookVerificationFailure.InvalidTimestamp);
        }

        var skewSeconds = Math.Abs(now.ToUnixTimeSeconds() - timestamp);
        var toleranceSeconds = (long)_configuration.TimestampTolerance.TotalSeconds;
        if (skewSeconds > toleranceSeconds)
        {
            return Fail(WebhookVerificationFailure.TimestampOutOfTolerance);
        }

        if (string.IsNullOrEmpty(signatureHeader))
        {
            return Fail(WebhookVerificationFailure.MissingSignature);
        }

        if (!signatureHeader.StartsWith(SignaturePrefix, StringComparison.Ordinal))
        {
            return Fail(WebhookVerificationFailure.MalformedSignature);
        }

        byte[] provided;
        try
        {
            provided = Convert.FromHexString(signatureHeader.Substring(SignaturePrefix.Length));
        }
        catch (FormatException)
        {
            return Fail(WebhookVerificationFailure.MalformedSignature);
        }

        if (provided.Length != HashLengthBytes)
        {
            return Fail(WebhookVerificationFailure.MalformedSignature);
        }

        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(secret));
        hmac.AppendData(Encoding.UTF8.GetBytes(timestampHeader + "."));
        hmac.AppendData(body);
        var expected = hmac.GetHashAndReset();

        return CryptographicOperations.FixedTimeEquals(expected, provided)
            ? WebhookVerificationResult.Accepted
            : Fail(WebhookVerificationFailure.SignatureMismatch);
    }

    private static WebhookVerificationResult Fail(WebhookVerificationFailure failure)
    {
        return new WebhookVerificationResult(failure);
    }
}
