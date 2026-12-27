using ACST.Database.ApplicationDbContextModels.Models;
using ACST.Domain.DTOs.Auth;
using ACST.Shared;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace ACST.Domain.Features.Auth.Otp;

public sealed class ResetPasswordHandler : IRequestHandler<ResetPasswordRequest, Result>
{
    private readonly AppDbContext _context;
    private readonly OtpService _otpService;

    public ResetPasswordHandler(AppDbContext context, OtpService otpService)
    {
        _context = context;
        _otpService = otpService;
    }

    #region Reset Password

    public async ValueTask<Result> Handle(ResetPasswordRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.NewPassword) || request.NewPassword.Length < 6)
        {
            return Result.Failure("Password must be at least 6 characters.");
        }

        if (!string.Equals(request.NewPassword, request.ConfirmPassword, StringComparison.Ordinal))
        {
            return Result.Failure("Passwords do not match.");
        }

        var normalizedEmail = OtpService.NormalizeEmail(request.Email);

        if (!_context.Database.IsRelational())
        {
            return await ExecuteResetAsync(normalizedEmail, request, cancellationToken);
        }

        return await _context.Database.CreateExecutionStrategy().ExecuteAsync(async token =>
        {
            _context.ChangeTracker.Clear();
            await using var transaction = await _context.Database.BeginTransactionAsync(token);
            var result = await ExecuteResetAsync(normalizedEmail, request, token);
            await transaction.CommitAsync(token);
            return result;
        }, cancellationToken);
    }

    private async Task<Result> ExecuteResetAsync(
        string normalizedEmail,
        ResetPasswordRequest request,
        CancellationToken cancellationToken)
    {
        var user = await OtpService.FindActiveUserByEmailAsync(_context, normalizedEmail, cancellationToken: cancellationToken);

        if (user is null || !user.IsEmailVerified)
        {
            OtpService.BurnConstantTime();
            return Result.Failure(AuthMessages.CodeInvalid);
        }

        var verifyResult = await _otpService.VerifyAsync(user, OtpPurpose.ResetPassword, request.Code, cancellationToken);
        if (verifyResult.IsFailure)
        {
            return verifyResult.ErrorType == ErrorType.Locked
                ? Result.Locked(AuthMessages.AccountLocked)
                : Result.Failure(AuthMessages.CodeInvalid);
        }

        var now = DateTime.UtcNow;
        user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.NewPassword);
        user.FailedAuthAttempts = 0;
        user.LockoutEnd = null;
        user.UpdatedAt = now;

        if (_context.Database.IsRelational())
        {
            await _context.SaveChangesAsync(cancellationToken);
            await _context.TblUsertokens
                .Where(tokenRow => tokenRow.UserId == user.UserId && tokenRow.IsRevoked != true)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(tokenRow => tokenRow.IsRevoked, true)
                    .SetProperty(tokenRow => tokenRow.UpdatedAt, now), cancellationToken);
        }
        else
        {
            var activeTokens = await _context.TblUsertokens
                .Where(tokenRow => tokenRow.UserId == user.UserId && tokenRow.IsRevoked != true)
                .ToListAsync(cancellationToken);

            foreach (var tokenRow in activeTokens)
            {
                tokenRow.IsRevoked = true;
                tokenRow.UpdatedAt = now;
            }

            await _context.SaveChangesAsync(cancellationToken);
        }

        return Result.Success("Your password has been reset. Please sign in.");
    }

    #endregion
}
