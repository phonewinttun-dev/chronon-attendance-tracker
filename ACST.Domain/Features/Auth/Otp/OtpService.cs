using System.Security.Cryptography;
using ACST.Database.ApplicationDbContextModels.Models;
using ACST.Domain.DTOs.Auth;
using ACST.Shared;
using FluentEmail.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace ACST.Domain.Features.Auth.Otp;

public sealed class OtpService
{
    public const int MaxFailedAttempts = 5;
    public const int LockoutDurationMinutes = 15;
    private const int CooldownSeconds = 60;
    private const int MaxSendsPerHour = 5;
    private const int ExpiryMinutes = 10;

    private static readonly string DummyBcryptHash = BCrypt.Net.BCrypt.HashPassword("chronon-constant-time-dummy-value");

    private readonly AppDbContext _context;
    private readonly IFluentEmail _fluentEmail;
    private readonly ILogger<OtpService> _logger;

    public OtpService(AppDbContext context, IFluentEmail fluentEmail, ILogger<OtpService> logger)
    {
        _context = context;
        _fluentEmail = fluentEmail;
        _logger = logger;
    }

    #region Helpers

    public static string NormalizeEmail(string email) => DevCode.NormalizeEmail(email);

    public static void BurnConstantTime()
    {
        try
        {
            _ = BCrypt.Net.BCrypt.Verify("invalid-attempt", DummyBcryptHash);
        }
        catch
        {
        }
    }

    public static bool IsAccountLocked(TblUser user, DateTime nowUtc) =>
        user.LockoutEnd is { } lockUntil && lockUntil > nowUtc;

    internal static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    internal static Task<TblUser?> FindActiveUserByEmailAsync(
        AppDbContext context,
        string normalizedEmail,
        bool includeRole = false,
        CancellationToken cancellationToken = default)
    {
        IQueryable<TblUser> query = includeRole
            ? context.TblUsers.Include(user => user.Role)
            : context.TblUsers;

        return context.Database.IsRelational()
            ? query.FirstOrDefaultAsync(user => user.Email == normalizedEmail && user.DeleteFlag != true, cancellationToken)
            : query.FirstOrDefaultAsync(
                user => user.Email != null && string.Equals(user.Email, normalizedEmail, StringComparison.OrdinalIgnoreCase) && user.DeleteFlag != true,
                cancellationToken);
    }

    #endregion

    #region Issue OTP

    public async Task<Result> IssueAsync(TblUser user, OtpPurpose purpose, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        if (IsAccountLocked(user, now))
        {
            return Result.Locked(AuthMessages.AccountLocked);
        }

        var purposeValue = purpose.ToString();

        var latest = await _context.TblOtpcodes
            .AsNoTracking()
            .Where(otp => otp.UserId == user.UserId && otp.Purpose == purposeValue && otp.DeleteFlag != true)
            .OrderByDescending(otp => otp.CreatedAt)
            .FirstOrDefaultAsync(ct);

        if (latest?.CreatedAt is { } lastCreated)
        {
            var elapsed = now - lastCreated;
            if (elapsed < TimeSpan.FromSeconds(CooldownSeconds))
            {
                var remaining = Math.Max(1, (int)Math.Ceiling(CooldownSeconds - elapsed.TotalSeconds));
                return Result.Failure($"Please wait {remaining} seconds before requesting another code.");
            }
        }

        var oneHourAgo = now.AddHours(-1);
        var recentCount = await _context.TblOtpcodes
            .CountAsync(otp => otp.UserId == user.UserId
                && otp.Purpose == purposeValue
                && otp.DeleteFlag != true
                && otp.CreatedAt >= oneHourAgo, ct);

        if (recentCount >= MaxSendsPerHour)
        {
            return Result.Failure("Too many codes requested. Try again later.");
        }

        var activeCodes = await _context.TblOtpcodes
            .Where(otp => otp.UserId == user.UserId
                && otp.Purpose == purposeValue
                && otp.DeleteFlag != true
                && otp.ConsumedAt == null
                && otp.ExpiresAt > now
                && otp.FailedAttempts < MaxFailedAttempts)
            .ToListAsync(ct);

        foreach (var active in activeCodes)
        {
            active.ConsumedAt = now;
            active.UpdatedAt = now;
        }

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var otpRow = new TblOtpcode
        {
            UserId = user.UserId,
            Purpose = purposeValue,
            CodeHash = BCrypt.Net.BCrypt.HashPassword(code),
            ExpiresAt = now.AddMinutes(ExpiryMinutes),
            FailedAttempts = 0,
            CreatedAt = now,
            UpdatedAt = now,
            DeleteFlag = false
        };

        _context.TblOtpcodes.Add(otpRow);
        await _context.SaveChangesAsync(ct);

        var subject = purpose == OtpPurpose.VerifyEmail
            ? "Verify your Chronon email"
            : "Reset your Chronon password";

        var actionText = purpose == OtpPurpose.VerifyEmail
            ? "verify your email address"
            : "reset your password";

        var body =
            $"Your Chronon verification code is: {code}\n\n" +
            $"Use this code to {actionText}. It is valid for {ExpiryMinutes} minutes.\n\n" +
            "If you did not request this, please ignore this email.";

        try
        {
            var sendResponse = await _fluentEmail
                .To(user.Email)
                .Subject(subject)
                .Body(body, isHtml: false)
                .SendAsync(ct);

            if (!sendResponse.Successful)
            {
                _logger.LogWarning("IssueAsync => Failed to send OTP email for purpose {Purpose}. Errors: {Errors}",
                    purposeValue, string.Join("; ", sendResponse.ErrorMessages));
                _context.TblOtpcodes.Remove(otpRow);
                await _context.SaveChangesAsync(ct);
                return Result.Failure(AuthMessages.SendFailed);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "IssueAsync => Exception while sending OTP email for purpose {Purpose}", purposeValue);
            _context.TblOtpcodes.Remove(otpRow);
            await _context.SaveChangesAsync(ct);
            return Result.Failure(AuthMessages.SendFailed);
        }

        return Result.Success("A new code has been sent.");
    }

    #endregion

    #region Verify OTP

    public Task<Result> VerifyAsync(TblUser user, OtpPurpose purpose, string code, CancellationToken ct = default) =>
        VerifyAndValidateAsync(user, purpose, code, extraCheck: null, ct);

    public async Task<Result> VerifyAndValidateAsync(
        TblUser user,
        OtpPurpose purpose,
        string code,
        Func<bool>? extraCheck,
        CancellationToken ct = default)
    {
        if (!_context.Database.IsRelational() || _context.Database.CurrentTransaction is not null)
        {
            return await VerifyCoreAsync(user, purpose, code, extraCheck, ct);
        }

        return await _context.Database.CreateExecutionStrategy().ExecuteAsync(async token =>
        {
            await using var transaction = await _context.Database.BeginTransactionAsync(token);
            var trackedUser = await _context.TblUsers.FirstOrDefaultAsync(
                existing => existing.UserId == user.UserId && existing.DeleteFlag != true,
                token);
            if (trackedUser is null)
            {
                BurnConstantTime();
                return Result.Failure(AuthMessages.CodeInvalid);
            }

            var result = await VerifyCoreAsync(trackedUser, purpose, code, extraCheck, token);
            await transaction.CommitAsync(token);
            return result;
        }, ct);
    }

    private async Task<Result> VerifyCoreAsync(
        TblUser user,
        OtpPurpose purpose,
        string code,
        Func<bool>? extraCheck,
        CancellationToken ct)
    {
        var now = DateTime.UtcNow;

        if (IsAccountLocked(user, now))
        {
            BurnConstantTime();
            return Result.Locked(AuthMessages.AccountLocked);
        }

        var purposeValue = purpose.ToString();
        TblOtpcode? otp;

        if (_context.Database.IsRelational())
        {
            otp = await _context.TblOtpcodes
                .FromSqlInterpolated($"""
                    SELECT *
                    FROM public."TblOtpCode"
                    WHERE "UserId" = {user.UserId}
                      AND "Purpose" = {purposeValue}
                      AND ("DeleteFlag" IS NOT TRUE)
                      AND "ConsumedAt" IS NULL
                      AND "ExpiresAt" > {now}
                      AND "FailedAttempts" < {MaxFailedAttempts}
                    ORDER BY "CreatedAt" DESC
                    LIMIT 1
                    FOR UPDATE
                    """)
                .FirstOrDefaultAsync(ct);
        }
        else
        {
            otp = await _context.TblOtpcodes
                .Where(row => row.UserId == user.UserId
                    && row.Purpose == purposeValue
                    && row.DeleteFlag != true
                    && row.ConsumedAt == null
                    && row.ExpiresAt > now
                    && row.FailedAttempts < MaxFailedAttempts)
                .OrderByDescending(row => row.CreatedAt)
                .FirstOrDefaultAsync(ct);
        }

        if (otp is null)
        {
            BurnConstantTime();
            return Result.Failure(AuthMessages.CodeInvalid);
        }

        var trimmedCode = code?.Trim() ?? string.Empty;
        var isCodeMatch = !string.IsNullOrEmpty(trimmedCode) && BCrypt.Net.BCrypt.Verify(trimmedCode, otp.CodeHash);
        var isExtraValid = isCodeMatch && (extraCheck is null || extraCheck());

        if (!isCodeMatch || !isExtraValid)
        {
            otp.FailedAttempts++;
            otp.UpdatedAt = now;
            user.FailedAuthAttempts++;
            user.UpdatedAt = now;

            var isNowLocked = otp.FailedAttempts >= MaxFailedAttempts || user.FailedAuthAttempts >= MaxFailedAttempts;
            if (isNowLocked)
            {
                user.LockoutEnd = now.AddMinutes(LockoutDurationMinutes);
                otp.ConsumedAt = now;
            }

            await _context.SaveChangesAsync(ct);

            return isNowLocked
                ? Result.Locked(AuthMessages.AccountLocked)
                : Result.Failure(AuthMessages.CodeInvalid);
        }

        otp.ConsumedAt = now;
        otp.UpdatedAt = now;
        user.FailedAuthAttempts = 0;
        user.LockoutEnd = null;
        user.UpdatedAt = now;
        await _context.SaveChangesAsync(ct);

        return Result.Success();
    }

    #endregion
}
