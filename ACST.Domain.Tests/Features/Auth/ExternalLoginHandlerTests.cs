using ACST.Database.ApplicationDbContextModels.Models;
using ACST.Domain.DTOs.Auth;
using ACST.Domain.Features.Auth;
using ACST.Domain.Features.Auth.External;
using ACST.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ACST.Domain.Tests.Features.Auth;

public sealed class ExternalLoginHandlerTests
{
    private const string Subject = "google-subject-1";
    private const string Email = "student@example.com";
    private const string Password = "StoredPass!123";

    private readonly AppDbContext _context = new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly FakeExternalAuthProvider _google = new("Google") { Identity = new ExternalIdentity(Subject, Email, "Student One") };

    #region New And Returning Users

    [Fact]
    [Trait("Category", "positive")]
    public async Task SignIn_NewUser_CreatesVerifiedAccountWithUserRoleAndNoPassword()
    {
        // Arrange
        await SeedUserRoleAsync();

        // Act
        var result = await SignInAsync();

        // Assert
        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal("User", result.Data!.RoleName);
        var user = await _context.TblUsers.Include(existing => existing.TblUserExternalLogins).SingleAsync();
        Assert.Equal((Email, "Student One", 1), (user.Email, user.FullName, user.RoleId));
        Assert.True(user.IsEmailVerified);
        Assert.Null(user.PasswordHash);
        var link = Assert.Single(user.TblUserExternalLogins);
        Assert.Equal(("Google", Subject), (link.Provider, link.SubjectId));
    }

    [Fact]
    [Trait("Category", "positive")]
    public async Task SignIn_ReturningUserWithChangedGoogleProfile_KeepsTheSameAccountEmailAndName()
    {
        // Arrange
        await SeedUserRoleAsync();
        await SignInAsync();
        _google.Identity = new ExternalIdentity(Subject, "changed@example.com", "Changed Name");

        // Act
        var result = await SignInAsync();

        // Assert
        Assert.True(result.IsSuccess, result.Message);
        var user = await _context.TblUsers.SingleAsync();
        Assert.Equal((Email, "Student One"), (user.Email, user.FullName));
    }

    [Theory]
    [Trait("Category", "edge-case")]
    [InlineData(null)]
    [InlineData("  ")]
    public async Task SignIn_NewUserWithoutDisplayName_UsesTheEmailNamePart(string? displayName)
    {
        // Arrange
        await SeedUserRoleAsync();
        _google.Identity = new ExternalIdentity(Subject, Email, displayName);

        // Act
        var result = await SignInAsync();

        // Assert
        Assert.Equal("student", result.Data!.FullName);
    }

    [Fact]
    [Trait("Category", "negative")]
    public async Task SignIn_UserRoleMissing_ReturnsSystemErrorAndCreatesNoAccount()
    {
        // Arrange (no role is seeded)

        // Act
        var result = await SignInAsync();

        // Assert
        Assert.Equal(ErrorType.SystemError, result.ErrorType);
        Assert.Equal(AuthMessages.ExternalSignInFailed("Google"), result.Message);
        Assert.Empty(await _context.TblUsers.ToListAsync());
        Assert.Empty(await _context.TblUserExternalLogins.ToListAsync());
    }

    [Fact]
    [Trait("Category", "positive")]
    public async Task SignIn_ReturnedSession_CanBeRefreshedAndSignedOut()
    {
        // Arrange
        await SeedUserRoleAsync();
        var auth = ExternalLoginTestKit.BuildAuthService(_context);
        var session = await SignInAsync();

        // Act
        var refreshed = await auth.RefreshTokenAsync(new RefreshTokenRequest { RefreshToken = session.Data!.RefreshToken });
        await auth.LogoutAsync(new LogoutRequest { RefreshToken = refreshed.Data!.RefreshToken });
        var afterSignOut = await auth.RefreshTokenAsync(new RefreshTokenRequest { RefreshToken = refreshed.Data.RefreshToken });

        // Assert
        Assert.True(refreshed.IsSuccess, refreshed.Message);
        Assert.True(afterSignOut.IsFailure);
    }

    [Fact]
    [Trait("Category", "positive")]
    public async Task SignIn_AnotherProvider_WorksThroughTheSameHandler()
    {
        // Arrange
        await SeedUserRoleAsync();
        var other = new FakeExternalAuthProvider("Other") { Identity = new ExternalIdentity("other-1", "other@example.com", "Other User") };
        var handler = ExternalLoginTestKit.BuildHandler(_context, _google, other);

        // Act
        var result = await handler.SignInAsync("Other", "credential");

        // Assert
        Assert.True(result.IsSuccess, result.Message);
        var link = await _context.TblUserExternalLogins.SingleAsync();
        Assert.Equal(("Other", "other-1"), (link.Provider, link.SubjectId));
    }

    #endregion

    #region Existing Accounts

    [Fact]
    [Trait("Category", "positive")]
    public async Task SignIn_VerifiedAccountWithSameEmail_IsLinkedAndKeepsPasswordAndProfile()
    {
        // Arrange
        await SeedUserRoleAsync();
        _context.TblRoles.Add(new TblRole { RoleId = 2, RoleName = "Lecturer", DeleteFlag = false });
        await SeedAccountAsync(isVerified: true, roleId: 2);
        _google.Identity = new ExternalIdentity(Subject, "  Student@Example.COM ", "Google Name");

        // Act
        var result = await SignInAsync();
        var passwordLogin = await ExternalLoginTestKit.BuildAuthService(_context).LoginAsync(new LoginRequest { Email = Email, Password = Password });

        // Assert
        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal("Lecturer", result.Data!.RoleName);
        Assert.True(passwordLogin.IsSuccess, passwordLogin.Message);
        var user = await _context.TblUsers.Include(existing => existing.TblUserExternalLogins).SingleAsync();
        Assert.Equal(("Stored Name", "+95911111111", 2), (user.FullName, user.MobileNum, user.RoleId));
        Assert.Equal(Subject, Assert.Single(user.TblUserExternalLogins).SubjectId);
    }

    [Fact]
    [Trait("Category", "security")]
    public async Task SignIn_UnverifiedAccountWithSameEmail_IsVerifiedAndLosesItsPassword()
    {
        // Arrange
        await SeedUserRoleAsync();
        await SeedAccountAsync(isVerified: false);

        // Act
        var result = await SignInAsync();
        var oldPasswordLogin = await ExternalLoginTestKit.BuildAuthService(_context).LoginAsync(new LoginRequest { Email = Email, Password = Password });

        // Assert
        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal("Invalid email or password.", oldPasswordLogin.Message);
        var user = await _context.TblUsers.Include(existing => existing.TblUserExternalLogins).SingleAsync();
        Assert.True(user.IsEmailVerified);
        Assert.Null(user.PasswordHash);
        Assert.Single(user.TblUserExternalLogins);
    }

    [Fact]
    [Trait("Category", "security")]
    public async Task SignIn_SecondGoogleIdentityWithSameEmail_IsRefusedAndTheLinkIsUnchanged()
    {
        // Arrange
        await SeedUserRoleAsync();
        await SignInAsync();
        _google.Identity = new ExternalIdentity("google-subject-2", Email, "Someone Else");

        // Act
        var result = await SignInAsync();

        // Assert
        Assert.Equal((false, AuthMessages.ExternalSignInFailed("Google")), (result.IsSuccess, result.Message));
        Assert.Equal(Subject, (await _context.TblUserExternalLogins.SingleAsync()).SubjectId);
    }

    #endregion

    #region Misuse

    [Fact]
    [Trait("Category", "security")]
    public async Task SignIn_RefusedCredential_ChangesNothing()
    {
        // Arrange
        await SeedUserRoleAsync();
        await SeedAccountAsync(isVerified: false);
        _google.Identity = null;

        // Act
        var result = await SignInAsync();

        // Assert
        Assert.Equal((ErrorType.Failure, AuthMessages.ExternalSignInFailed("Google")), (result.ErrorType, result.Message));
        var user = await _context.TblUsers.SingleAsync();
        Assert.False(user.IsEmailVerified);
        Assert.NotNull(user.PasswordHash);
        Assert.Empty(await _context.TblUserExternalLogins.ToListAsync());
        Assert.Empty(await _context.TblUsertokens.ToListAsync());
    }

    [Theory]
    [Trait("Category", "security")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SignIn_LockedAccount_IsRefusedWithoutLinkingOrUnlocking(bool isAlreadyLinked)
    {
        // Arrange
        await SeedUserRoleAsync();
        var lockoutEnd = DateTime.UtcNow.AddMinutes(10);
        var user = await SeedAccountAsync(isVerified: true, lockoutEnd: lockoutEnd);
        if (isAlreadyLinked)
        {
            _context.TblUserExternalLogins.Add(new TblUserExternalLogin { Provider = "Google", SubjectId = Subject, UserId = user.UserId });
            await _context.SaveChangesAsync();
        }

        // Act
        var result = await SignInAsync();

        // Assert
        Assert.Equal((ErrorType.Locked, AuthMessages.AccountLocked), (result.ErrorType, result.Message));
        Assert.Equal(lockoutEnd, (await _context.TblUsers.SingleAsync()).LockoutEnd);
        Assert.Equal(isAlreadyLinked ? 1 : 0, await _context.TblUserExternalLogins.CountAsync());
        Assert.Empty(await _context.TblUsertokens.ToListAsync());
    }

    [Fact]
    [Trait("Category", "security")]
    public async Task SignIn_CreatedAndConflictingAccounts_LogNoCredentialOrEmail()
    {
        // Arrange
        await SeedUserRoleAsync();
        var logger = new CapturingLogger<ExternalLoginHandler>();

        // Act
        await SignInAsync(logger);
        _google.Identity = new ExternalIdentity("google-subject-2", Email, "Someone Else");
        await SignInAsync(logger);

        // Assert
        Assert.Equal(2, logger.Entries.Count);
        Assert.All(logger.Entries, entry =>
        {
            Assert.DoesNotContain("credential", entry);
            Assert.DoesNotContain(Email, entry);
        });
    }

    #endregion

    #region Helpers

    private async Task<TblUser> SeedAccountAsync(bool isVerified, int roleId = 1, DateTime? lockoutEnd = null)
    {
        var user = new TblUser
        {
            Email = Email,
            FullName = "Stored Name",
            MobileNum = "+95911111111",
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(Password),
            RoleId = roleId,
            IsEmailVerified = isVerified,
            LockoutEnd = lockoutEnd,
            DeleteFlag = false
        };
        _context.TblUsers.Add(user);
        await _context.SaveChangesAsync();
        return user;
    }

    private async Task<Result<LoginResponse>> SignInAsync(ILogger<ExternalLoginHandler>? logger = null) =>
        await ExternalLoginTestKit.BuildHandler(_context, logger, _google).Handle(new GoogleLoginRequest { IdToken = "credential" }, CancellationToken.None);

    private async Task SeedUserRoleAsync()
    {
        _context.TblRoles.Add(new TblRole { RoleId = 1, RoleName = "User", DeleteFlag = false });
        await _context.SaveChangesAsync();
    }

    #endregion
}

internal sealed class FakeExternalAuthProvider(string name) : IExternalAuthProvider
{
    public string Name => name;

    public ExternalIdentity? Identity { get; set; }

    public Task<Result<ExternalIdentity>> VerifyAsync(string credential, CancellationToken cancellationToken = default) =>
        Task.FromResult(Identity is null ? Result<ExternalIdentity>.Failure("refused") : Result<ExternalIdentity>.Success(Identity));
}

internal static class ExternalLoginTestKit
{
    private static readonly IConfiguration Configuration = new ConfigurationBuilder()
        .AddInMemoryCollection([
            new("JwtSettings:SecretKey", "super-secret-test-key-with-at-least-32-chars"),
            new("JwtSettings:Issuer", "Chronon"),
            new("JwtSettings:Audience", "ChrononUsers"),
            new("JwtSettings:AccessTokenExpiryMinutes", "15"),
            new("JwtSettings:RefreshTokenExpiryDays", "7")
        ])
        .Build();

    public static AuthService BuildAuthService(AppDbContext db) => new(db, new TokenService(Configuration), Configuration);

    public static ExternalLoginHandler BuildHandler(AppDbContext db, params IExternalAuthProvider[] providers) => BuildHandler(db, null, providers);

    public static ExternalLoginHandler BuildHandler(AppDbContext db, ILogger<ExternalLoginHandler>? logger, params IExternalAuthProvider[] providers) =>
        new(db, BuildAuthService(db), providers, logger ?? NullLogger<ExternalLoginHandler>.Instance);
}
