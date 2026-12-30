using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ACST.Database.ApplicationDbContextModels.Models;
using ACST.Domain.DTOs.Auth;
using ACST.Domain.Features.Auth.Otp;
using ACST.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace ACST.Domain.Features.Auth;

public sealed class AuthService : IAuthService
{
    private const int MaxFailedLoginAttempts = OtpService.MaxFailedAttempts;
    private const int LockoutDurationMinutes = OtpService.LockoutDurationMinutes;
    private static readonly TimeSpan RefreshReuseGraceWindow = TimeSpan.FromSeconds(5);

    private readonly AppDbContext _context;
    private readonly ITokenService _tokenService;
    private readonly IConfiguration _configuration;
    private readonly ILogger<AuthService>? _logger;

    public AuthService(
        AppDbContext context,
        ITokenService tokenService,
        IConfiguration configuration,
        ILogger<AuthService>? logger = null)
    {
        _context = context;
        _tokenService = tokenService;
        _configuration = configuration;
        _logger = logger;
    }

    #region Login

    public async Task<Result<LoginResponse>> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default)
    {
        var normalizedEmail = OtpService.NormalizeEmail(request.Email);
        var now = DateTime.UtcNow;

        var user = await OtpService.FindActiveUserByEmailAsync(_context, normalizedEmail, includeRole: true, cancellationToken);

        if (user is null)
        {
            OtpService.BurnConstantTime();
            return Result<LoginResponse>.Failure("Invalid email or password.");
        }

        if (OtpService.IsAccountLocked(user, now))
        {
            OtpService.BurnConstantTime();
            return Result<LoginResponse>.Locked(AuthMessages.AccountLocked);
        }

        if (string.IsNullOrEmpty(user.PasswordHash))
        {
            // There is no password to guess, so do not count this toward locking the owner out.
            OtpService.BurnConstantTime();
            return Result<LoginResponse>.Failure("Invalid email or password.");
        }

        if (!VerifyPassword(request.Password, user.PasswordHash))
        {
            user.FailedAuthAttempts++;
            user.UpdatedAt = now;

            var isNowLocked = user.FailedAuthAttempts >= MaxFailedLoginAttempts;
            if (isNowLocked)
            {
                user.LockoutEnd = now.AddMinutes(LockoutDurationMinutes);
                _logger?.LogWarning("[ACST.Domain] LoginAsync => Account locked for 15 minutes after {Attempts} failed attempts for UserId={UserId}",
                    user.FailedAuthAttempts, user.UserId);
            }

            await _context.SaveChangesAsync(cancellationToken);

            return isNowLocked
                ? Result<LoginResponse>.Locked(AuthMessages.AccountLocked)
                : Result<LoginResponse>.Failure("Invalid email or password.");
        }

        if (user.FailedAuthAttempts > 0 || user.LockoutEnd is not null)
        {
            user.FailedAuthAttempts = 0;
            user.LockoutEnd = null;
            user.UpdatedAt = now;
            await _context.SaveChangesAsync(cancellationToken);
        }

        if (!user.IsEmailVerified)
        {
            return Result<LoginResponse>.Failure(AuthMessages.EmailNotVerified);
        }

        return await CreateSessionAsync(user, cancellationToken);
    }

    #endregion

    #region Create Session

    public async Task<Result<LoginResponse>> CreateSessionAsync(TblUser user, CancellationToken cancellationToken = default)
    {
        var permissions = await _context.TblRolepermissions
            .Where(rolePermission => rolePermission.RoleId == user.RoleId
                && rolePermission.DeleteFlag != true
                && rolePermission.Permission != null
                && rolePermission.Permission.PermissionName != null)
            .Select(rolePermission => rolePermission.Permission!.PermissionName!)
            .ToListAsync(cancellationToken);

        var accessToken = _tokenService.GenerateAccessToken(user, permissions);
        var refreshTokenString = _tokenService.GenerateRefreshToken();
        var hashedRefreshToken = HashToken(refreshTokenString);
        var now = DateTime.UtcNow;

        var userToken = new TblUsertoken
        {
            UserId = user.UserId,
            RefreshToken = hashedRefreshToken,
            IsRevoked = false,
            ExpiresAt = now.AddDays(GetRefreshTokenExpiryInDays()),
            CreatedAt = now,
            UpdatedAt = now,
            DeleteFlag = false
        };

        _context.TblUsertokens.Add(userToken);
        await _context.SaveChangesAsync(cancellationToken);

        var response = new LoginResponse
        {
            AccessToken = accessToken,
            RefreshToken = refreshTokenString,
            FullName = user.FullName ?? string.Empty,
            Email = user.Email ?? string.Empty,
            RoleName = user.Role?.RoleName ?? string.Empty,
            Permissions = permissions
        };

        return Result<LoginResponse>.Success(response, "Login successful.");
    }

    #endregion

    #region Refresh Token

    public async Task<Result<LoginResponse>> RefreshTokenAsync(RefreshTokenRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.RefreshToken))
        {
            return Result<LoginResponse>.Failure("Invalid or expired refresh token.");
        }

        var hashedIncomingToken = HashToken(request.RefreshToken);

        if (!_context.Database.IsRelational())
        {
            return await ExecuteRefreshAsync(hashedIncomingToken, cancellationToken);
        }

        return await _context.Database.CreateExecutionStrategy().ExecuteAsync(async token =>
        {
            _context.ChangeTracker.Clear();
            await using var transaction = await _context.Database.BeginTransactionAsync(token);
            var result = await ExecuteRefreshAsync(hashedIncomingToken, token);
            await transaction.CommitAsync(token);
            return result;
        }, cancellationToken);
    }

    private async Task<Result<LoginResponse>> ExecuteRefreshAsync(string hashedIncomingToken, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;

        var userToken = await _context.TblUsertokens
            .Include(tokenRow => tokenRow.User!)
            .ThenInclude(user => user.Role)
            .FirstOrDefaultAsync(
                tokenRow => tokenRow.RefreshToken == hashedIncomingToken && tokenRow.DeleteFlag != true,
                cancellationToken);

        if (userToken is null || userToken.User is null || userToken.User.DeleteFlag == true)
        {
            return Result<LoginResponse>.Failure("Invalid or expired refresh token.");
        }

        if (userToken.IsRevoked == true)
        {
            var revokedAt = userToken.UpdatedAt ?? DateTime.MinValue;
            if (now - revokedAt > RefreshReuseGraceWindow && userToken.UserId is { } compromisedUserId)
            {
                _logger?.LogWarning(
                    "[ACST.Domain] RefreshTokenAsync => Revoked refresh token replayed outside grace window for UserId={UserId}; revoking all active sessions",
                    compromisedUserId);
                await RevokeAllUserTokensAsync(compromisedUserId, now, cancellationToken);
            }

            return Result<LoginResponse>.Failure("Invalid or expired refresh token.");
        }

        if (userToken.ExpiresAt < now)
        {
            return Result<LoginResponse>.Failure("Invalid or expired refresh token.");
        }

        var user = userToken.User;

        if (_context.Database.IsRelational())
        {
            var rowsAffected = await _context.TblUsertokens
                .Where(tokenRow => tokenRow.UserTokenId == userToken.UserTokenId
                    && tokenRow.IsRevoked != true
                    && tokenRow.DeleteFlag != true)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(tokenRow => tokenRow.IsRevoked, true)
                    .SetProperty(tokenRow => tokenRow.UpdatedAt, now), cancellationToken);

            if (rowsAffected != 1)
            {
                return Result<LoginResponse>.Failure("Invalid or expired refresh token.");
            }
        }
        else
        {
            userToken.IsRevoked = true;
            userToken.UpdatedAt = now;
        }

        var permissions = await _context.TblRolepermissions
            .Where(rolePermission => rolePermission.RoleId == user.RoleId
                && rolePermission.DeleteFlag != true
                && rolePermission.Permission != null
                && rolePermission.Permission.PermissionName != null)
            .Select(rolePermission => rolePermission.Permission!.PermissionName!)
            .ToListAsync(cancellationToken);

        var newAccessToken = _tokenService.GenerateAccessToken(user, permissions);
        var newRefreshTokenString = _tokenService.GenerateRefreshToken();
        var newHashedRefreshToken = HashToken(newRefreshTokenString);

        var newUserToken = new TblUsertoken
        {
            UserId = user.UserId,
            RefreshToken = newHashedRefreshToken,
            IsRevoked = false,
            ExpiresAt = now.AddDays(GetRefreshTokenExpiryInDays()),
            CreatedAt = now,
            UpdatedAt = now,
            DeleteFlag = false
        };

        _context.TblUsertokens.Add(newUserToken);
        await _context.SaveChangesAsync(cancellationToken);

        var response = new LoginResponse
        {
            AccessToken = newAccessToken,
            RefreshToken = newRefreshTokenString,
            FullName = user.FullName ?? string.Empty,
            Email = user.Email ?? string.Empty,
            RoleName = user.Role?.RoleName ?? string.Empty,
            Permissions = permissions
        };

        return Result<LoginResponse>.Success(response, "Tokens refreshed successfully.");
    }

    #endregion

    #region Logout

    public async Task<Result> LogoutAsync(LogoutRequest request, CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(request.RefreshToken))
        {
            var hashedToken = HashToken(request.RefreshToken);
            var userToken = await _context.TblUsertokens
                .FirstOrDefaultAsync(tokenRow => tokenRow.RefreshToken == hashedToken && tokenRow.DeleteFlag != true, cancellationToken);
            if (userToken is not null)
            {
                userToken.IsRevoked = true;
                userToken.UpdatedAt = DateTime.UtcNow;
                await _context.SaveChangesAsync(cancellationToken);
            }
        }

        // Same answer for unknown tokens, so the endpoint does not reveal which tokens exist.
        return Result.Success("Signed out.");
    }

    #endregion

    #region User Management

    public async Task<Result> UpdateProfileAsync(int userId, UpdateProfileRequest request, CancellationToken cancellationToken = default)
    {
        var user = await _context.TblUsers.FirstOrDefaultAsync(existing => existing.UserId == userId && existing.DeleteFlag != true, cancellationToken);
        if (user is null)
        {
            return Result.Failure("User account not found.");
        }

        user.FullName = request.FullName;
        user.MobileNum = request.MobileNum;
        user.UpdatedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync(cancellationToken);

        return Result.Success("Profile updated successfully.");
    }

    public async Task<Result<List<UserAccountResponse>>> GetAllUsersAsync(CancellationToken cancellationToken = default)
    {
        var users = await _context.TblUsers
            .AsNoTracking()
            .Where(user => user.DeleteFlag != true)
            .Select(user => new UserAccountResponse
            {
                UserId = user.UserId,
                FullName = user.FullName ?? string.Empty,
                Email = user.Email ?? string.Empty,
                MobileNum = user.MobileNum,
                RoleId = user.RoleId,
                RoleName = user.Role != null ? user.Role.RoleName : string.Empty,
                CreatedAt = user.CreatedAt
            })
            .ToListAsync(cancellationToken);

        return Result<List<UserAccountResponse>>.Success(users);
    }

    public async Task<Result<UserAccountResponse>> DeleteUserAsync(int userId, CancellationToken cancellationToken = default)
    {
        var user = await _context.TblUsers
            .Include(existing => existing.Role)
            .FirstOrDefaultAsync(existing => existing.UserId == userId && existing.DeleteFlag != true, cancellationToken);
        if (user is null)
        {
            return Result<UserAccountResponse>.Failure("User account not found.");
        }

        var now = DateTime.UtcNow;
        user.DeleteFlag = true;
        user.UpdatedAt = now;
        await _context.SaveChangesAsync(cancellationToken);
        await RevokeAllUserTokensAsync(userId, now, cancellationToken);

        return Result<UserAccountResponse>.Success(new UserAccountResponse
        {
            UserId = user.UserId,
            FullName = user.FullName ?? string.Empty,
            Email = user.Email ?? string.Empty,
            MobileNum = user.MobileNum,
            RoleId = user.RoleId,
            RoleName = user.Role?.RoleName,
            CreatedAt = user.CreatedAt
        });
    }

    #endregion

    #region Helper Functions

    private async Task RevokeAllUserTokensAsync(int userId, DateTime now, CancellationToken cancellationToken)
    {
        if (_context.Database.IsRelational())
        {
            await _context.TblUsertokens
                .Where(tokenRow => tokenRow.UserId == userId && tokenRow.IsRevoked != true)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(tokenRow => tokenRow.IsRevoked, true)
                    .SetProperty(tokenRow => tokenRow.UpdatedAt, now), cancellationToken);
        }
        else
        {
            var activeTokens = await _context.TblUsertokens
                .Where(tokenRow => tokenRow.UserId == userId && tokenRow.IsRevoked != true)
                .ToListAsync(cancellationToken);

            foreach (var activeToken in activeTokens)
            {
                activeToken.IsRevoked = true;
                activeToken.UpdatedAt = now;
            }

            await _context.SaveChangesAsync(cancellationToken);
        }
    }

    private static bool VerifyPassword(string password, string passwordHash)
    {
        if (string.IsNullOrEmpty(password) || string.IsNullOrEmpty(passwordHash))
        {
            return false;
        }

        try
        {
            return BCrypt.Net.BCrypt.Verify(password, passwordHash);
        }
        catch
        {
            return false;
        }
    }

    private static string HashToken(string token)
    {
        var hashedBytes = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return Convert.ToBase64String(hashedBytes);
    }

    private double GetRefreshTokenExpiryInDays()
    {
        if (double.TryParse(_configuration["JwtSettings:RefreshTokenExpiryDays"], NumberStyles.Float, CultureInfo.InvariantCulture, out var days))
        {
            return Math.Clamp(days, 7, 30);
        }

        return 30;
    }

    #endregion
}
