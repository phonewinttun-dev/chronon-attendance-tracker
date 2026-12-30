using ACST.Shared;

namespace ACST.Domain.Features.Auth.External;

public interface IExternalAuthProvider
{
    string Name { get; }

    // Success means the provider proved both the identity and the ownership of the email.
    Task<Result<ExternalIdentity>> VerifyAsync(string credential, CancellationToken cancellationToken = default);
}

public sealed record ExternalIdentity(string SubjectId, string Email, string? FullName);
