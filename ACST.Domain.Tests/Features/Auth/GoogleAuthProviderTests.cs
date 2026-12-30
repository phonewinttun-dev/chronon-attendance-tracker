using System.Security.Cryptography;
using System.Text.Json;
using ACST.Domain.Features.Auth.External;
using Google.Apis.Auth;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace ACST.Domain.Tests.Features.Auth;

public sealed class GoogleAuthProviderTests
{
    private const string ClientId = "chronon.apps.googleusercontent.com";
    private const string TokenEmail = "student@example.com";

    private readonly CapturingLogger<GoogleAuthProvider> _logger = new();

    // Google's library checks these claims before it downloads certificates, so the tests stay offline.
    [Theory]
    [Trait("Category", "security")]
    [InlineData("other-app.apps.googleusercontent.com", "https://accounts.google.com", 60, "'aud'")]
    [InlineData(ClientId, "https://accounts.google.com", -60, "expired")]
    [InlineData(ClientId, "https://evil.example.com", 60, "issuer")]
    public async Task Verify_TokenWithAWrongClaim_IsRefusedForThatReasonAndNotLogged(string audience, string issuer, int expiresInMinutes, string reason)
    {
        // Arrange
        var token = CreateToken(audience, issuer, expiresInMinutes);

        // Act
        var result = await BuildProvider(ClientId).VerifyAsync(token);

        // Assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(_logger.Entries);
        Assert.Contains(reason, entry, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(TokenEmail, entry);
        Assert.All(token.Split('.'), part => Assert.DoesNotContain(part, entry));
    }

    [Theory]
    [Trait("Category", "security")]
    [InlineData("a.b.c")]
    [InlineData("not-a-token")]
    [InlineData("")]
    [InlineData(null)]
    public async Task Verify_MalformedToken_IsRefusedWithoutAnException(string? token)
    {
        // Arrange
        var provider = BuildProvider(ClientId);

        // Act
        var result = await provider.VerifyAsync(token!);

        // Assert
        Assert.True(result.IsFailure);
    }

    [Theory]
    [Trait("Category", "security")]
    [InlineData(null)]
    [InlineData("  ")]
    public async Task Verify_ServerClientIdMissing_IsRefused(string? clientId)
    {
        // Arrange
        var token = CreateToken(ClientId, "https://accounts.google.com", 60);

        // Act
        var result = await BuildProvider(clientId).VerifyAsync(token);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Contains("ClientId is not set", Assert.Single(_logger.Entries));
    }

    [Theory]
    [Trait("Category", "security")]
    [InlineData(true, "subject", TokenEmail, true)]
    [InlineData(false, "subject", TokenEmail, false)]
    [InlineData(true, null, TokenEmail, false)]
    [InlineData(true, "subject", " ", false)]
    public void ReadIdentity_RequiresVerifiedEmailSubjectAndEmail(bool isEmailVerified, string? subject, string? email, bool isAccepted)
    {
        // Arrange
        var payload = new GoogleJsonWebSignature.Payload { EmailVerified = isEmailVerified, Subject = subject, Email = email, Name = "Student" };

        // Act
        var identity = GoogleAuthProvider.ReadIdentity(payload);

        // Assert
        Assert.Equal(isAccepted ? new ExternalIdentity("subject", TokenEmail, "Student") : null, identity);
    }

    private GoogleAuthProvider BuildProvider(string? clientId) =>
        new(new ConfigurationBuilder().AddInMemoryCollection([new("GoogleCalendar:ClientId", clientId)]).Build(), _logger);

    private static string CreateToken(string audience, string issuer, int expiresInMinutes)
    {
        var now = DateTimeOffset.UtcNow;
        var header = Encode(new { alg = "RS256", typ = "JWT", kid = "local-test-key" });
        var payload = Encode(new
        {
            iss = issuer,
            aud = audience,
            sub = "subject",
            email = TokenEmail,
            email_verified = true,
            iat = now.AddMinutes(expiresInMinutes - 60).ToUnixTimeSeconds(),
            exp = now.AddMinutes(expiresInMinutes).ToUnixTimeSeconds()
        });
        using var key = RSA.Create(2048);
        var signature = key.SignData(System.Text.Encoding.ASCII.GetBytes($"{header}.{payload}"), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return $"{header}.{payload}.{Base64UrlEncoder.Encode(signature)}";
    }

    private static string Encode(object value) => Base64UrlEncoder.Encode(JsonSerializer.SerializeToUtf8Bytes(value));
}

internal sealed class CapturingLogger<T> : ILogger<T>
{
    public List<string> Entries { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Entries.Add($"{formatter(state, exception)} {exception}");
}
