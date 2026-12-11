using System;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using PluginEngine.Configuration;
using PluginEngine.Integration;
using Xunit;

namespace PluginEngine.Tests;

public class WebhookVerifierTests
{
    private const string Secret = "test-webhook-secret";
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
    private static readonly byte[] Body = Encoding.UTF8.GetBytes("{\"event\":\"plugin.created\"}");

    private static WebhookConfiguration CreateConfiguration(string? secret = Secret, int maxPayloadSizeBytes = WebhookConfiguration.DefaultMaxPayloadSizeBytes)
    {
        return new WebhookConfiguration
        {
            Enabled = true,
            Secret = secret,
            MaxPayloadSizeBytes = maxPayloadSizeBytes,
        };
    }

    private static string Sign(string secret, string timestamp, byte[] body)
    {
        var prefix = Encoding.UTF8.GetBytes(timestamp + ".");
        var message = new byte[prefix.Length + body.Length];
        prefix.CopyTo(message, 0);
        body.CopyTo(message, prefix.Length);
        var digest = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), message);
        return "sha256=" + Convert.ToHexString(digest).ToLowerInvariant();
    }

    private static string TimestampAt(DateTimeOffset moment)
    {
        return moment.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public void Verify_ValidSignature_ReturnsAccepted()
    {
        // Arrange
        var verifier = new WebhookVerifier(CreateConfiguration());
        var timestamp = TimestampAt(Now);
        var signature = Sign(Secret, timestamp, Body);

        // Act
        var result = verifier.Verify(Body, signature, timestamp, Now);

        // Assert
        result.IsValid.Should().BeTrue();
        result.Failure.Should().Be(WebhookVerificationFailure.None);
    }

    [Fact]
    public void Verify_UppercaseHexSignature_ReturnsAccepted()
    {
        // Arrange
        var verifier = new WebhookVerifier(CreateConfiguration());
        var timestamp = TimestampAt(Now);
        var signature = "sha256=" + Sign(Secret, timestamp, Body)["sha256=".Length..].ToUpperInvariant();

        // Act
        var result = verifier.Verify(Body, signature, timestamp, Now);

        // Assert
        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public void Verify_TamperedBody_ReturnsSignatureMismatch()
    {
        // Arrange
        var verifier = new WebhookVerifier(CreateConfiguration());
        var timestamp = TimestampAt(Now);
        var signature = Sign(Secret, timestamp, Body);
        var tampered = Encoding.UTF8.GetBytes("{\"event\":\"plugin.deleted\"}");

        // Act
        var result = verifier.Verify(tampered, signature, timestamp, Now);

        // Assert
        result.IsValid.Should().BeFalse();
        result.Failure.Should().Be(WebhookVerificationFailure.SignatureMismatch);
    }

    [Fact]
    public void Verify_WrongSecret_ReturnsSignatureMismatch()
    {
        // Arrange
        var verifier = new WebhookVerifier(CreateConfiguration());
        var timestamp = TimestampAt(Now);
        var signature = Sign("another-secret", timestamp, Body);

        // Act
        var result = verifier.Verify(Body, signature, timestamp, Now);

        // Assert
        result.IsValid.Should().BeFalse();
        result.Failure.Should().Be(WebhookVerificationFailure.SignatureMismatch);
    }

    [Fact]
    public void Verify_TimestampOlderThanTolerance_ReturnsTimestampOutOfTolerance()
    {
        // Arrange
        var verifier = new WebhookVerifier(CreateConfiguration());
        var staleTimestamp = TimestampAt(Now.AddMinutes(-6));
        var signature = Sign(Secret, staleTimestamp, Body);

        // Act
        var result = verifier.Verify(Body, signature, staleTimestamp, Now);

        // Assert
        result.IsValid.Should().BeFalse();
        result.Failure.Should().Be(WebhookVerificationFailure.TimestampOutOfTolerance);
    }

    [Fact]
    public void Verify_TimestampInFutureBeyondTolerance_ReturnsTimestampOutOfTolerance()
    {
        // Arrange
        var verifier = new WebhookVerifier(CreateConfiguration());
        var futureTimestamp = TimestampAt(Now.AddMinutes(6));
        var signature = Sign(Secret, futureTimestamp, Body);

        // Act
        var result = verifier.Verify(Body, signature, futureTimestamp, Now);

        // Assert
        result.Failure.Should().Be(WebhookVerificationFailure.TimestampOutOfTolerance);
    }

    [Fact]
    public void Verify_CustomTolerance_AcceptsTimestampWithinIt()
    {
        // Arrange
        var configuration = CreateConfiguration();
        configuration.TimestampTolerance = TimeSpan.FromMinutes(10);
        var verifier = new WebhookVerifier(configuration);
        var timestamp = TimestampAt(Now.AddMinutes(-8));
        var signature = Sign(Secret, timestamp, Body);

        // Act
        var result = verifier.Verify(Body, signature, timestamp, Now);

        // Assert
        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public void Verify_PayloadLargerThanLimit_ReturnsPayloadTooLarge()
    {
        // Arrange
        var verifier = new WebhookVerifier(CreateConfiguration(maxPayloadSizeBytes: Body.Length - 1));
        var timestamp = TimestampAt(Now);
        var signature = Sign(Secret, timestamp, Body);

        // Act
        var result = verifier.Verify(Body, signature, timestamp, Now);

        // Assert
        result.IsValid.Should().BeFalse();
        result.Failure.Should().Be(WebhookVerificationFailure.PayloadTooLarge);
    }

    [Fact]
    public void Verify_PayloadExactlyAtLimit_IsNotRejectedForSize()
    {
        // Arrange
        var verifier = new WebhookVerifier(CreateConfiguration(maxPayloadSizeBytes: Body.Length));
        var timestamp = TimestampAt(Now);
        var signature = Sign(Secret, timestamp, Body);

        // Act
        var result = verifier.Verify(Body, signature, timestamp, Now);

        // Assert
        result.IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("md5=0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("sha256=")]
    [InlineData("sha256=abc")]
    [InlineData("sha256=zz00000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("sha256=00000000000000000000000000000000000000000000000000000000000000000")]
    public void Verify_MalformedSignatureHeader_ReturnsMalformedSignature(string signatureHeader)
    {
        // Arrange
        var verifier = new WebhookVerifier(CreateConfiguration());
        var timestamp = TimestampAt(Now);

        // Act
        var result = verifier.Verify(Body, signatureHeader, timestamp, Now);

        // Assert
        result.IsValid.Should().BeFalse();
        result.Failure.Should().Be(WebhookVerificationFailure.MalformedSignature);
    }

    [Fact]
    public void Verify_MissingSignatureHeader_ReturnsMissingSignature()
    {
        // Arrange
        var verifier = new WebhookVerifier(CreateConfiguration());
        var timestamp = TimestampAt(Now);

        // Act
        var result = verifier.Verify(Body, null, timestamp, Now);

        // Assert
        result.Failure.Should().Be(WebhookVerificationFailure.MissingSignature);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-1")]
    [InlineData("12.5")]
    [InlineData("yesterday")]
    public void Verify_InvalidTimestampHeader_ReturnsInvalidTimestamp(string timestampHeader)
    {
        // Arrange
        var verifier = new WebhookVerifier(CreateConfiguration());
        var signature = Sign(Secret, timestampHeader, Body);

        // Act
        var result = verifier.Verify(Body, signature, timestampHeader, Now);

        // Assert
        result.IsValid.Should().BeFalse();
        result.Failure.Should().BeOneOf(WebhookVerificationFailure.MissingTimestamp, WebhookVerificationFailure.InvalidTimestamp);
    }

    [Fact]
    public void Verify_NoSecretConfigured_ReturnsNotConfigured()
    {
        // Arrange
        var verifier = new WebhookVerifier(CreateConfiguration(secret: null));
        var timestamp = TimestampAt(Now);
        var signature = Sign(Secret, timestamp, Body);

        // Act
        var result = verifier.Verify(Body, signature, timestamp, Now);

        // Assert
        result.Failure.Should().Be(WebhookVerificationFailure.NotConfigured);
    }

    [Fact]
    public void Constructor_NullConfiguration_ThrowsArgumentNullException()
    {
        // Arrange
        WebhookConfiguration? configuration = null;

        // Act
        var act = () => new WebhookVerifier(configuration!);

        // Assert
        act.Should().Throw<ArgumentNullException>();
    }
}
