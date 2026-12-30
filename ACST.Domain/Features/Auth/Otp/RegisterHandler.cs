using ACST.Database.ApplicationDbContextModels.Models;
using ACST.Domain.DTOs.Auth;
using ACST.Shared;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace ACST.Domain.Features.Auth.Otp;

public sealed class RegisterHandler : IRequestHandler<RegisterRequest, Result<RegisterResponse>>
{
    private readonly AppDbContext _context;
    private readonly OtpService _otpService;

    public RegisterHandler(AppDbContext context, OtpService otpService)
    {
        _context = context;
        _otpService = otpService;
    }

    public async ValueTask<Result<RegisterResponse>> Handle(RegisterRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Password) || request.Password.Length < 6)
        {
            return Result<RegisterResponse>.Failure("Password must be at least 6 characters.");
        }

        if (!string.Equals(request.Password, request.ConfirmPassword, StringComparison.Ordinal))
        {
            return Result<RegisterResponse>.Failure("Passwords do not match.");
        }

        var normalizedEmail = OtpService.NormalizeEmail(request.Email);
        var now = DateTime.UtcNow;

        var existingUser = await OtpService.FindActiveUserByEmailAsync(_context, normalizedEmail, cancellationToken: cancellationToken);

        if (existingUser is not null)
        {
            return await RegisterAgainAsync(existingUser, normalizedEmail, request, cancellationToken);
        }
        else
        {
            var role = await _context.TblRoles.FirstOrDefaultAsync(r => r.RoleName == "User" && r.DeleteFlag != true, cancellationToken);

            if (role is null)
            {
                return Result<RegisterResponse>.Failure("Default role 'User' could not be found.");
            }

            var user = new TblUser
            {
                Email = normalizedEmail,
                FullName = request.FullName,
                MobileNum = request.MobileNum,
                PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.Password),
                RoleId = role.RoleId,
                IsEmailVerified = false,
                CreatedAt = now,
                UpdatedAt = now,
                DeleteFlag = false
            };

            _context.TblUsers.Add(user);
            try
            {
                await _context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (OtpService.IsUniqueViolation(exception))
            {
                // Another request took this email first, so handle this one as a repeat registration.
                _context.ChangeTracker.Clear();
                var winner = await OtpService.FindActiveUserByEmailAsync(_context, normalizedEmail, cancellationToken: cancellationToken);
                if (winner is null)
                {
                    throw;
                }

                return await RegisterAgainAsync(winner, normalizedEmail, request, cancellationToken);
            }

            var issueResult = await _otpService.IssueAsync(user, OtpPurpose.VerifyEmail, cancellationToken);
            if (issueResult.IsFailure)
            {
                return Result<RegisterResponse>.Failure(issueResult.Message);
            }
        }

        return CodeSent(normalizedEmail);
    }

    private async Task<Result<RegisterResponse>> RegisterAgainAsync(
        TblUser user,
        string normalizedEmail,
        RegisterRequest request,
        CancellationToken cancellationToken)
    {
        if (user.IsEmailVerified)
        {
            return Result<RegisterResponse>.Failure("Email is already registered.");
        }

        // Send the code first, so a blocked or failed request leaves the pending account unchanged.
        var reissueResult = await _otpService.IssueAsync(user, OtpPurpose.VerifyEmail, cancellationToken);
        if (reissueResult.IsFailure)
        {
            return Result<RegisterResponse>.Failure(reissueResult.Message);
        }

        // Sending and hashing take time. Never replace the password if the owner verified the account meanwhile.
        var passwordHash = BCrypt.Net.BCrypt.HashPassword(request.Password);
        return await TryReplacePendingDetailsAsync(user, request, passwordHash, cancellationToken)
            ? CodeSent(normalizedEmail)
            : Result<RegisterResponse>.Failure("Email is already registered.");
    }

    private async Task<bool> TryReplacePendingDetailsAsync(TblUser user, RegisterRequest request, string passwordHash, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        if (_context.Database.IsRelational())
        {
            // One statement checks and writes, so nothing can verify the account in between.
            return await _context.TblUsers
                .Where(existing => existing.UserId == user.UserId && existing.DeleteFlag != true && !existing.IsEmailVerified)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(existing => existing.FullName, request.FullName)
                    .SetProperty(existing => existing.MobileNum, request.MobileNum)
                    .SetProperty(existing => existing.PasswordHash, passwordHash)
                    .SetProperty(existing => existing.UpdatedAt, now), cancellationToken) == 1;
        }

        await _context.Entry(user).ReloadAsync(cancellationToken);
        if (user.IsEmailVerified)
        {
            return false;
        }

        user.FullName = request.FullName;
        user.MobileNum = request.MobileNum;
        user.PasswordHash = passwordHash;
        user.UpdatedAt = now;
        await _context.SaveChangesAsync(cancellationToken);
        return true;
    }

    private static Result<RegisterResponse> CodeSent(string normalizedEmail) =>
        Result<RegisterResponse>.Success(
            new RegisterResponse
            {
                Email = normalizedEmail,
                RequiresVerification = true
            },
            "Verification code sent to your email.");
}
