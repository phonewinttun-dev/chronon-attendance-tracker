using ACST.Database.ApplicationDbContextModels.Models;
using ACST.Domain.DTOs.Auth;
using ACST.Shared;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace ACST.Domain.Features.Auth.Otp;

public sealed class VerifyEmailHandler : IRequestHandler<VerifyEmailRequest, Result<LoginResponse>>
{
    private readonly AppDbContext _context;
    private readonly OtpService _otpService;
    private readonly IAuthService _authService;

    public VerifyEmailHandler(AppDbContext context, OtpService otpService, IAuthService authService)
    {
        _context = context;
        _otpService = otpService;
        _authService = authService;
    }

    #region Verify Email

    public async ValueTask<Result<LoginResponse>> Handle(VerifyEmailRequest request, CancellationToken cancellationToken)
    {
        var normalizedEmail = OtpService.NormalizeEmail(request.Email);

        if (!_context.Database.IsRelational())
        {
            return await ExecuteVerifyAsync(normalizedEmail, request, cancellationToken);
        }

        return await _context.Database.CreateExecutionStrategy().ExecuteAsync(async token =>
        {
            _context.ChangeTracker.Clear();
            await using var transaction = await _context.Database.BeginTransactionAsync(token);
            var result = await ExecuteVerifyAsync(normalizedEmail, request, token);
            await transaction.CommitAsync(token);
            return result;
        }, cancellationToken);
    }

    private async Task<Result<LoginResponse>> ExecuteVerifyAsync(
        string normalizedEmail,
        VerifyEmailRequest request,
        CancellationToken cancellationToken)
    {
        var user = await OtpService.FindActiveUserByEmailAsync(_context, normalizedEmail, includeRole: true, cancellationToken);

        if (user is null || user.IsEmailVerified || string.IsNullOrEmpty(user.PasswordHash))
        {
            OtpService.BurnConstantTime();
            return Result<LoginResponse>.Failure(AuthMessages.VerificationInvalid);
        }

        // Verify OTP and password together inside one locked flow to prevent pre-OTP password oracles.
        var verifyResult = await _otpService.VerifyAndValidateAsync(
            user,
            OtpPurpose.VerifyEmail,
            request.Code,
            () => BCrypt.Net.BCrypt.Verify(request.Password, user.PasswordHash),
            cancellationToken);

        if (verifyResult.IsFailure)
        {
            return verifyResult.ErrorType == ErrorType.Locked
                ? Result<LoginResponse>.Locked(AuthMessages.AccountLocked)
                : Result<LoginResponse>.Failure(AuthMessages.VerificationInvalid);
        }

        user.IsEmailVerified = true;
        user.UpdatedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync(cancellationToken);

        return await _authService.CreateSessionAsync(user, cancellationToken);
    }

    #endregion
}
