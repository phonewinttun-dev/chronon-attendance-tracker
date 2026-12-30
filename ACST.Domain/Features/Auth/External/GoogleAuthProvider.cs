using ACST.Shared;
using Google.Apis.Auth;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace ACST.Domain.Features.Auth.External;

public sealed class GoogleAuthProvider : IExternalAuthProvider
{
    public const string ProviderName = "Google";

    private readonly IConfiguration _configuration;
    private readonly ILogger<GoogleAuthProvider> _logger;

    public GoogleAuthProvider(IConfiguration configuration, ILogger<GoogleAuthProvider> logger)
    {
        _configuration = configuration;
        _logger = logger;
    }

    public string Name => ProviderName;

    #region Verify

    public async Task<Result<ExternalIdentity>> VerifyAsync(string credential, CancellationToken cancellationToken = default)
    {
        // The library skips the audience check when no audience is given, so missing setup must be refused here.
        var clientId = _configuration["GoogleCalendar:ClientId"];
        if (string.IsNullOrWhiteSpace(clientId))
        {
            return Refuse("GoogleCalendar:ClientId is not set");
        }

        try
        {
            var settings = new GoogleJsonWebSignature.ValidationSettings { Audience = [clientId] };
            var payload = await GoogleJsonWebSignature.ValidateAsync(credential, settings).WaitAsync(cancellationToken);
            var identity = ReadIdentity(payload);
            return identity is null ? Refuse("the email is unverified, or the subject or email is missing") : Result<ExternalIdentity>.Success(identity);
        }
        catch (Exception exception) when (exception is not (HttpRequestException or OperationCanceledException))
        {
            // Junk input raises several exception types. Only Google's own messages are logged, because parser messages may repeat parts of the token.
            return Refuse(exception is InvalidJwtException ? exception.Message : exception.GetType().Name);
        }
    }

    public static ExternalIdentity? ReadIdentity(GoogleJsonWebSignature.Payload payload) =>
        payload.EmailVerified && !string.IsNullOrWhiteSpace(payload.Subject) && !string.IsNullOrWhiteSpace(payload.Email)
            ? new ExternalIdentity(payload.Subject, payload.Email, payload.Name)
            : null;

    private Result<ExternalIdentity> Refuse(string reason)
    {
        _logger.LogWarning("[ACST.Domain] VerifyAsync => Google sign-in refused: {Reason}", reason);
        return Result<ExternalIdentity>.Failure("Google credential refused.");
    }

    #endregion
}
