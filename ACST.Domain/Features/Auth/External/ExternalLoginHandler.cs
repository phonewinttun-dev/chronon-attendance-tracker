using ACST.Database.ApplicationDbContextModels.Models;
using ACST.Domain.DTOs.Auth;
using ACST.Domain.Features.Auth.Otp;
using ACST.Shared;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ACST.Domain.Features.Auth.External;

public sealed class ExternalLoginHandler : IRequestHandler<GoogleLoginRequest, Result<LoginResponse>>
{
    private readonly AppDbContext _context;
    private readonly IAuthService _authService;
    private readonly IEnumerable<IExternalAuthProvider> _providers;
    private readonly ILogger<ExternalLoginHandler> _logger;

    public ExternalLoginHandler(
        AppDbContext context,
        IAuthService authService,
        IEnumerable<IExternalAuthProvider> providers,
        ILogger<ExternalLoginHandler> logger)
    {
        _context = context;
        _authService = authService;
        _providers = providers;
        _logger = logger;
    }

    #region Sign In

    public async ValueTask<Result<LoginResponse>> Handle(GoogleLoginRequest request, CancellationToken cancellationToken) =>
        await SignInAsync(GoogleAuthProvider.ProviderName, request.IdToken, cancellationToken);

    public async Task<Result<LoginResponse>> SignInAsync(string providerName, string? credential, CancellationToken cancellationToken = default)
    {
        var provider = _providers.Single(candidate => candidate.Name == providerName);
        var verification = await provider.VerifyAsync(credential ?? string.Empty, cancellationToken);
        if (verification.IsFailure)
        {
            return Result<LoginResponse>.Failure(AuthMessages.ExternalSignInFailed(providerName));
        }

        var identity = verification.Data! with { Email = OtpService.NormalizeEmail(verification.Data!.Email) };

        Result<TblUser> account;
        try
        {
            account = await ResolveAccountAsync(providerName, identity, cancellationToken);
        }
        catch (DbUpdateException exception) when (OtpService.IsUniqueViolation(exception))
        {
            // Another request created the account first. Its row is visible now, so handle this one as the later attempt.
            account = await ResolveAccountAsync(providerName, identity, cancellationToken);
        }

        return account.IsFailure
            ? Result<LoginResponse>.Failure(account.Message, account.ErrorType)
            : await _authService.CreateSessionAsync(account.Data!, cancellationToken);
    }

    #endregion

    #region Resolve Account

    private async Task<Result<TblUser>> ResolveAccountAsync(string providerName, ExternalIdentity identity, CancellationToken cancellationToken)
    {
        if (!_context.Database.IsRelational())
        {
            return await ExecuteResolveAsync(providerName, identity, cancellationToken);
        }

        return await _context.Database.CreateExecutionStrategy().ExecuteAsync(async token =>
        {
            _context.ChangeTracker.Clear();
            await using var transaction = await _context.Database.BeginTransactionAsync(token);
            var result = await ExecuteResolveAsync(providerName, identity, token);
            await transaction.CommitAsync(token);
            return result;
        }, cancellationToken);
    }

    private async Task<Result<TblUser>> ExecuteResolveAsync(string providerName, ExternalIdentity identity, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var link = await _context.TblUserExternalLogins
            .FirstOrDefaultAsync(existing => existing.Provider == providerName && existing.SubjectId == identity.SubjectId, cancellationToken);

        var user = link is null ? null : await LockActiveUserAsync(link.UserId, cancellationToken);
        var isLinked = user is not null;
        if (user is null)
        {
            var emailMatch = await OtpService.FindActiveUserByEmailAsync(_context, identity.Email, cancellationToken: cancellationToken);
            if (emailMatch is not null)
            {
                // Stop tracking the unlocked copy, so the locked read below returns the row's current values.
                _context.Entry(emailMatch).State = EntityState.Detached;
                user = await LockActiveUserAsync(emailMatch.UserId, cancellationToken);
            }
        }

        if (user is null)
        {
            return await CreateAccountAsync(providerName, identity, link, now, cancellationToken);
        }

        if (OtpService.IsAccountLocked(user, now))
        {
            return Result<TblUser>.Locked(AuthMessages.AccountLocked);
        }

        if (!isLinked)
        {
            var accountLink = await _context.TblUserExternalLogins
                .FirstOrDefaultAsync(existing => existing.UserId == user.UserId && existing.Provider == providerName, cancellationToken);
            if (accountLink is not null && accountLink.SubjectId != identity.SubjectId)
            {
                _logger.LogWarning("[ACST.Domain] ExecuteResolveAsync => UserId={UserId} is already linked to another {Provider} identity", user.UserId, providerName);
                return Result<TblUser>.Failure(AuthMessages.ExternalSignInFailed(providerName));
            }

            if (accountLink is null)
            {
                LinkIdentity(link, user, providerName, identity.SubjectId, now);
            }

            if (!user.IsEmailVerified)
            {
                // Whoever set this password never proved they own the email.
                user.PasswordHash = null;
                user.IsEmailVerified = true;
            }

            user.UpdatedAt = now;
        }

        if (user.FailedAuthAttempts > 0 || user.LockoutEnd is not null)
        {
            user.FailedAuthAttempts = 0;
            user.LockoutEnd = null;
            user.UpdatedAt = now;
        }

        await _context.SaveChangesAsync(cancellationToken);
        return Result<TblUser>.Success(user);
    }

    private async Task<Result<TblUser>> CreateAccountAsync(
        string providerName,
        ExternalIdentity identity,
        TblUserExternalLogin? existingLink,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var role = await _context.TblRoles.FirstOrDefaultAsync(existing => existing.RoleName == "User" && existing.DeleteFlag != true, cancellationToken);
        if (role is null)
        {
            _logger.LogError("[ACST.Domain] CreateAccountAsync => Default role 'User' could not be found");
            return Result<TblUser>.SystemError(AuthMessages.ExternalSignInFailed(providerName));
        }

        var user = new TblUser
        {
            Email = identity.Email,
            FullName = string.IsNullOrWhiteSpace(identity.FullName) ? identity.Email.Split('@')[0] : identity.FullName.Trim(),
            Role = role,
            IsEmailVerified = true,
            CreatedAt = now,
            UpdatedAt = now,
            DeleteFlag = false
        };
        _context.TblUsers.Add(user);
        LinkIdentity(existingLink, user, providerName, identity.SubjectId, now);
        await _context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("[ACST.Domain] CreateAccountAsync => Created UserId={UserId} from {Provider} sign-in", user.UserId, providerName);
        return Result<TblUser>.Success(user);
    }

    #endregion

    #region Helpers

    // The row lock makes sign-ins, and a registration changing the same account, wait for each other.
    private async Task<TblUser?> LockActiveUserAsync(int userId, CancellationToken cancellationToken)
    {
        var users = _context.Database.IsRelational()
            ? _context.TblUsers.FromSqlInterpolated($"""SELECT * FROM public."TblUser" WHERE "UserId" = {userId} AND "DeleteFlag" IS NOT TRUE FOR UPDATE""")
            : _context.TblUsers.Where(existing => existing.UserId == userId && existing.DeleteFlag != true);

        return await users.Include(existing => existing.Role).FirstOrDefaultAsync(cancellationToken);
    }

    // An existing link still belongs to a deleted account, so it moves to the person's current one.
    private void LinkIdentity(TblUserExternalLogin? existingLink, TblUser user, string providerName, string subjectId, DateTime now)
    {
        if (existingLink is null)
        {
            _context.TblUserExternalLogins.Add(new TblUserExternalLogin { Provider = providerName, SubjectId = subjectId, User = user, CreatedAt = now });
            return;
        }

        existingLink.User = user;
        existingLink.CreatedAt = now;
    }

    #endregion
}
