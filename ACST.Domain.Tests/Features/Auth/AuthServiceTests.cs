using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ACST.Database.ApplicationDbContextModels.Models;
using ACST.Domain.DTOs.Auth;
using ACST.Domain.Features.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace ACST.Domain.Tests.Features.Auth;

public class AuthServiceTests
{
    private readonly AppDbContext _context;
    private readonly AuthService _service;

    public AuthServiceTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        _context = new AppDbContext(options);
        var configuration = new ConfigurationBuilder().Build();
        var tokenService = new DummyTokenService();

        _service = new AuthService(_context, tokenService, configuration);
    }

    [Fact]
    [Trait("Category", "positive")]
    [Trait("Category", "critical-path")]
    [Trait("Category", "security")]
    public async Task LoginAsync_ValidCredentials_ReturnsSuccessWithTokens()
    {
        // Arrange
        var role = new TblRole { RoleId = 1, RoleName = "Lecturer", DeleteFlag = false };
        _context.TblRoles.Add(role);

        var passwordHash = BCrypt.Net.BCrypt.HashPassword("SecretPass123");

        var user = new TblUser
        {
            UserId = 10,
            Email = "lecturer@example.com",
            FullName = "Lecturer Jane",
            PasswordHash = passwordHash,
            RoleId = 1,
            Role = role,
            IsEmailVerified = true,
            DeleteFlag = false
        };
        _context.TblUsers.Add(user);
        await _context.SaveChangesAsync();

        var loginRequest = new LoginRequest
        {
            Email = "  LECTURER@Example.com ",
            Password = "SecretPass123"
        };

        // Act
        var result = await _service.LoginAsync(loginRequest);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Data);
        Assert.Equal("Lecturer Jane", result.Data.FullName);
        Assert.Equal("mock.access.token", result.Data.AccessToken);
    }

    [Fact]
    [Trait("Category", "negative")]
    [Trait("Category", "security")]
    public async Task RefreshTokenAsync_AcceptsTokenButNotItsStoredHash()
    {
        // Arrange
        var user = new TblUser { Email = "refresh@example.com", IsEmailVerified = true, DeleteFlag = false };
        _context.TblUsers.Add(user);
        await _context.SaveChangesAsync();
        var session = await _service.CreateSessionAsync(user);
        var storedHash = (await _context.TblUsertokens.SingleAsync()).RefreshToken;

        // Act
        var withHash = await _service.RefreshTokenAsync(new RefreshTokenRequest { RefreshToken = storedHash });
        var withToken = await _service.RefreshTokenAsync(new RefreshTokenRequest { RefreshToken = session.Data!.RefreshToken });

        // Assert
        Assert.True(withHash.IsFailure);
        Assert.True(withToken.IsSuccess, withToken.Message);
    }

    [Fact]
    [Trait("Category", "positive")]
    [Trait("Category", "security")]
    public async Task LogoutAsync_KnownToken_CannotBeRefreshedAgain()
    {
        // Arrange
        var user = new TblUser { Email = "logout@example.com", IsEmailVerified = true, DeleteFlag = false };
        _context.TblUsers.Add(user);
        await _context.SaveChangesAsync();
        var refreshToken = (await _service.CreateSessionAsync(user)).Data!.RefreshToken;

        // Act
        var logout = await _service.LogoutAsync(new LogoutRequest { RefreshToken = refreshToken });
        var refresh = await _service.RefreshTokenAsync(new RefreshTokenRequest { RefreshToken = refreshToken });

        // Assert
        Assert.True(logout.IsSuccess);
        Assert.True(refresh.IsFailure);
    }

    [Fact]
    [Trait("Category", "negative")]
    [Trait("Category", "security")]
    public async Task LogoutAsync_UnknownToken_StillReturnsSuccess()
    {
        // Arrange
        var request = new LogoutRequest { RefreshToken = "unknown" };

        // Act
        var result = await _service.LogoutAsync(request);

        // Assert
        Assert.True(result.IsSuccess);
    }

    [Fact]
    [Trait("Category", "positive")]
    public async Task CreateSessionAsync_UsesConfiguredRefreshTokenLifetime()
    {
        // Arrange
        var configuration = new ConfigurationBuilder().AddInMemoryCollection([new("JwtSettings:RefreshTokenExpiryDays", "9")]).Build();
        var service = new AuthService(_context, new DummyTokenService(), configuration);
        var user = new TblUser { Email = "lifetime@example.com", IsEmailVerified = true, DeleteFlag = false };
        _context.TblUsers.Add(user);
        await _context.SaveChangesAsync();

        // Act
        await service.CreateSessionAsync(user);

        // Assert
        var expiresAt = (await _context.TblUsertokens.SingleAsync()).ExpiresAt;
        Assert.InRange(expiresAt!.Value, DateTime.UtcNow.AddDays(8.9), DateTime.UtcNow.AddDays(9.1));
    }

    [Fact]
    [Trait("Category", "negative")]
    [Trait("Category", "security")]
    public async Task LoginAsync_UnverifiedUser_ReturnsEmailNotVerifiedFailure()
    {
        // Arrange
        var role = new TblRole { RoleId = 1, RoleName = "User", DeleteFlag = false };
        _context.TblRoles.Add(role);

        var passwordHash = BCrypt.Net.BCrypt.HashPassword("SecretPass123");
        _context.TblUsers.Add(new TblUser
        {
            UserId = 11,
            Email = "unverified@example.com",
            FullName = "Unverified User",
            PasswordHash = passwordHash,
            RoleId = 1,
            Role = role,
            IsEmailVerified = false,
            DeleteFlag = false
        });
        await _context.SaveChangesAsync();

        // Act
        var result = await _service.LoginAsync(new LoginRequest
        {
            Email = "unverified@example.com",
            Password = "SecretPass123"
        });

        // Assert
        Assert.False(result.IsSuccess);
        Assert.Equal(AuthMessages.EmailNotVerified, result.Message);
    }

    [Fact]
    [Trait("Category", "negative")]
    [Trait("Category", "security")]
    public async Task LoginAsync_InvalidPassword_ReturnsFailure()
    {
        // Arrange
        var passwordHash = BCrypt.Net.BCrypt.HashPassword("CorrectPassword");

        _context.TblUsers.Add(new TblUser
        {
            Email = "user@example.com",
            PasswordHash = passwordHash,
            IsEmailVerified = true,
            DeleteFlag = false
        });
        await _context.SaveChangesAsync();

        var loginRequest = new LoginRequest
        {
            Email = "user@example.com",
            Password = "WrongPassword"
        };

        // Act
        var result = await _service.LoginAsync(loginRequest);

        // Assert
        Assert.False(result.IsSuccess);
        Assert.Equal("Invalid email or password.", result.Message);
    }

    [Fact]
    [Trait("Category", "positive")]
    [Trait("Category", "critical-path")]
    public async Task DeleteUserAsync_UserExists_SoftDeletesUserAndReturnsSuccess()
    {
        // Arrange
        var role = new TblRole
        {
            RoleId = 1,
            RoleName = "Lecturer",
            DeleteFlag = false
        };
        _context.TblRoles.Add(role);

        var user = new TblUser
        {
            UserId = 1,
            FullName = "John Doe",
            Email = "john.doe@example.com",
            MobileNum = "+95912345678",
            RoleId = 1,
            Role = role,
            CreatedAt = DateTime.UtcNow.AddDays(-10),
            UpdatedAt = DateTime.UtcNow.AddDays(-10),
            DeleteFlag = false
        };
        _context.TblUsers.Add(user);
        await _context.SaveChangesAsync();

        // Act
        var result = await _service.DeleteUserAsync(1);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.False(result.IsFailure);
        Assert.NotNull(result.Data);
        Assert.Equal(1, result.Data.UserId);
        Assert.Equal("John Doe", result.Data.FullName);
        Assert.Equal("john.doe@example.com", result.Data.Email);
        Assert.Equal("+95912345678", result.Data.MobileNum);
        Assert.Equal(1, result.Data.RoleId);
        Assert.Equal("Lecturer", result.Data.RoleName);
        Assert.Equal(user.CreatedAt, result.Data.CreatedAt);

        // Verify persistence in database
        var updatedUser = await _context.TblUsers.FirstOrDefaultAsync(u => u.UserId == 1);
        Assert.NotNull(updatedUser);
        Assert.True(updatedUser.DeleteFlag);
        Assert.NotNull(updatedUser.UpdatedAt);
        Assert.True(updatedUser.UpdatedAt > DateTime.UtcNow.AddMinutes(-1));
    }

    [Fact]
    [Trait("Category", "negative")]
    public async Task DeleteUserAsync_UserDoesNotExist_ReturnsFailure()
    {
        // Act
        var result = await _service.DeleteUserAsync(999);

        // Assert
        Assert.True(result.IsFailure);
        Assert.False(result.IsSuccess);
        Assert.Null(result.Data);
        Assert.Equal("User account not found.", result.Message);
    }

    [Fact]
    [Trait("Category", "negative")]
    [Trait("Category", "boundary")]
    public async Task DeleteUserAsync_UserAlreadyDeleted_ReturnsFailure()
    {
        // Arrange
        var user = new TblUser
        {
            UserId = 2,
            FullName = "Already Deleted",
            Email = "deleted@example.com",
            DeleteFlag = true,
            CreatedAt = DateTime.UtcNow.AddDays(-5)
        };
        _context.TblUsers.Add(user);
        await _context.SaveChangesAsync();

        // Act
        var result = await _service.DeleteUserAsync(2);

        // Assert
        Assert.True(result.IsFailure);
        Assert.False(result.IsSuccess);
        Assert.Null(result.Data);
        Assert.Equal("User account not found.", result.Message);
    }

    [Fact]
    [Trait("Category", "positive")]
    public async Task DeleteUserAsync_UserWithoutRole_ReturnsSuccessWithNullRoleName()
    {
        // Arrange
        var user = new TblUser
        {
            UserId = 3,
            FullName = "User Without Role",
            Email = "norole@example.com",
            RoleId = null,
            Role = null,
            DeleteFlag = false,
            CreatedAt = DateTime.UtcNow
        };
        _context.TblUsers.Add(user);
        await _context.SaveChangesAsync();

        // Act
        var result = await _service.DeleteUserAsync(3);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Data);
        Assert.Equal(3, result.Data.UserId);
        Assert.Null(result.Data.RoleId);
        Assert.Null(result.Data.RoleName);

        var updatedUser = await _context.TblUsers.FirstOrDefaultAsync(u => u.UserId == 3);
        Assert.NotNull(updatedUser);
        Assert.True(updatedUser.DeleteFlag);
    }

    [Fact]
    [Trait("Category", "negative")]
    public async Task DeleteUserAsync_CancellationTokenCancelled_ThrowsOperationCanceledException()
    {
        // Arrange
        var user = new TblUser
        {
            UserId = 4,
            FullName = "Cancel Test User",
            Email = "cancel@example.com",
            DeleteFlag = false
        };
        _context.TblUsers.Add(user);
        await _context.SaveChangesAsync();

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        // Act & Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await _service.DeleteUserAsync(4, cts.Token);
        });
    }

    [Fact]
    [Trait("Category", "negative")]
    [Trait("Category", "security")]
    public async Task LoginAsync_FiveFailedAttempts_LocksAccountForFifteenMinutes()
    {
        // Arrange
        var user = new TblUser
        {
            Email = "locklogin@example.com",
            PasswordHash = BCrypt.Net.BCrypt.HashPassword("CorrectPass!123"),
            IsEmailVerified = true,
            DeleteFlag = false
        };
        _context.TblUsers.Add(user);
        await _context.SaveChangesAsync();

        var badRequest = new LoginRequest { Email = "locklogin@example.com", Password = "WrongPassword!" };

        // Act
        for (var attempt = 1; attempt <= 4; attempt++)
        {
            var res = await _service.LoginAsync(badRequest);
            Assert.True(res.IsFailure);
            Assert.Equal("Invalid email or password.", res.Message);
        }

        var fifth = await _service.LoginAsync(badRequest);
        var withCorrectWhileLocked = await _service.LoginAsync(new LoginRequest
        {
            Email = "locklogin@example.com",
            Password = "CorrectPass!123"
        });

        // Assert
        Assert.Equal(ACST.Shared.ErrorType.Locked, fifth.ErrorType);
        Assert.Equal(AuthMessages.AccountLocked, fifth.Message);
        Assert.Equal(ACST.Shared.ErrorType.Locked, withCorrectWhileLocked.ErrorType);
        Assert.NotNull(user.LockoutEnd);
    }

    [Fact]
    [Trait("Category", "negative")]
    [Trait("Category", "security")]
    public async Task RefreshTokenAsync_ReusedAfterGraceWindow_RevokesAllActiveTokensForUser()
    {
        // Arrange
        var user = new TblUser { Email = "reuse@example.com", IsEmailVerified = true, DeleteFlag = false };
        _context.TblUsers.Add(user);
        await _context.SaveChangesAsync();

        var initial = await _service.CreateSessionAsync(user);
        var rotated = await _service.RefreshTokenAsync(new RefreshTokenRequest { RefreshToken = initial.Data!.RefreshToken });
        Assert.True(rotated.IsSuccess);

        var revokedTokenRow = await _context.TblUsertokens.FirstAsync(row => row.IsRevoked == true);
        revokedTokenRow.UpdatedAt = DateTime.UtcNow.AddSeconds(-10);
        await _context.SaveChangesAsync();

        // Act
        var replay = await _service.RefreshTokenAsync(new RefreshTokenRequest { RefreshToken = initial.Data.RefreshToken });
        var afterReplay = await _service.RefreshTokenAsync(new RefreshTokenRequest { RefreshToken = rotated.Data!.RefreshToken });

        // Assert
        Assert.True(replay.IsFailure);
        Assert.True(afterReplay.IsFailure);
    }

    [Fact]
    [Trait("Category", "positive")]
    [Trait("Category", "security")]
    public async Task RefreshTokenAsync_ReusedWithinGraceWindow_DoesNotRevokeNewerToken()
    {
        // Arrange
        var user = new TblUser { Email = "grace@example.com", IsEmailVerified = true, DeleteFlag = false };
        _context.TblUsers.Add(user);
        await _context.SaveChangesAsync();

        var initial = await _service.CreateSessionAsync(user);
        var rotated = await _service.RefreshTokenAsync(new RefreshTokenRequest { RefreshToken = initial.Data!.RefreshToken });
        Assert.True(rotated.IsSuccess);

        // Act (replay immediately within 5-second multi-tab grace window)
        var replay = await _service.RefreshTokenAsync(new RefreshTokenRequest { RefreshToken = initial.Data.RefreshToken });
        var validFollowUp = await _service.RefreshTokenAsync(new RefreshTokenRequest { RefreshToken = rotated.Data!.RefreshToken });

        // Assert
        Assert.True(replay.IsFailure);
        Assert.True(validFollowUp.IsSuccess);
    }

    [Fact]
    [Trait("Category", "positive")]
    [Trait("Category", "security")]
    public async Task DeleteUserAsync_RevokesAllActiveRefreshTokens()
    {
        // Arrange
        var user = new TblUser { UserId = 99, Email = "deltokens@example.com", IsEmailVerified = true, DeleteFlag = false };
        _context.TblUsers.Add(user);
        await _context.SaveChangesAsync();
        await _service.CreateSessionAsync(user);

        // Act
        var deleted = await _service.DeleteUserAsync(99);

        // Assert
        Assert.True(deleted.IsSuccess);
        var tokens = await _context.TblUsertokens.Where(row => row.UserId == 99).ToListAsync();
        Assert.All(tokens, tokenRow => Assert.True(tokenRow.IsRevoked));
    }

    [Fact]
    [Trait("Category", "security")]
    public async Task LoginAsync_AccountWithoutPassword_IsRefusedGenericallyAndNeverLocks()
    {
        // Arrange
        _context.TblUsers.Add(new TblUser { UserId = 77, Email = "google.only@example.com", PasswordHash = null, IsEmailVerified = true, DeleteFlag = false });
        await _context.SaveChangesAsync();
        var messages = new List<string>();

        // Act
        for (var attempt = 0; attempt < 6; attempt++)
        {
            messages.Add((await _service.LoginAsync(new LoginRequest { Email = "google.only@example.com", Password = "Guess!123" })).Message);
        }

        // Assert
        Assert.All(messages, message => Assert.Equal("Invalid email or password.", message));
        var user = await _context.TblUsers.SingleAsync(existing => existing.UserId == 77);
        Assert.Equal(0, user.FailedAuthAttempts);
        Assert.Null(user.LockoutEnd);
    }

    private class DummyTokenService : ITokenService
    {
        private int _counter;
        public string GenerateAccessToken(TblUser user, IEnumerable<string>? permissions = null) => "mock.access.token";
        public string GenerateRefreshToken() => $"mock.refresh.token.{Interlocked.Increment(ref _counter)}";
        public ClaimsPrincipal GetPrincipalFromExpiredToken(string token) => new ClaimsPrincipal();
    }
}
