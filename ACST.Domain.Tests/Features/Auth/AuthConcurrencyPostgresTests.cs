using System.Text.RegularExpressions;
using ACST.Database.ApplicationDbContextModels.Models;
using ACST.Domain.DTOs.Auth;
using ACST.Domain.Features.Auth;
using ACST.Domain.Features.Auth.Otp;
using ACST.Shared;
using FluentEmail.Core;
using FluentEmail.Core.Defaults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ACST.Domain.Tests.Features.Auth;

public sealed class AuthConcurrencyPostgresTests : PostgresTestBase
{
    private static IConfiguration BuildJwtConfig() => new ConfigurationBuilder()
        .AddInMemoryCollection([
            new("JwtSettings:SecretKey", "super-secret-test-key-with-at-least-32-chars"),
            new("JwtSettings:Issuer", "Chronon"),
            new("JwtSettings:Audience", "ChrononUsers"),
            new("JwtSettings:AccessTokenExpiryMinutes", "15"),
            new("JwtSettings:RefreshTokenExpiryDays", "7")
        ])
        .Build();

    [PostgresFact]
    [Trait("Category", "security")]
    public async Task RefreshToken_FiveConcurrentCallsWithSameToken_OnlyOneSucceeds()
    {
        // Arrange
        var config = BuildJwtConfig();
        string initialRefreshToken;
        await using (var setupDb = Db())
        {
            var user = await setupDb.TblUsers.FirstAsync(existing => existing.UserId == _userId);
            var auth = new AuthService(setupDb, new TokenService(config), config);
            var session = await auth.CreateSessionAsync(user);
            Assert.True(session.IsSuccess);
            initialRefreshToken = session.Data!.RefreshToken;
        }

        // Act
        var tasks = Enumerable.Range(0, 5).Select(async _ =>
        {
            await using var concurrentDb = Db();
            var auth = new AuthService(concurrentDb, new TokenService(config), config);
            return await auth.RefreshTokenAsync(new RefreshTokenRequest { RefreshToken = initialRefreshToken });
        });
        var results = await Task.WhenAll(tasks);

        // Assert
        Assert.Equal(1, results.Count(result => result.IsSuccess));
        Assert.Equal(4, results.Count(result => result.IsFailure));
    }

    [PostgresFact]
    [Trait("Category", "security")]
    public async Task OtpVerify_TenConcurrentWrongCalls_EnforcesFiveAttemptLimitAndLocksAccount()
    {
        // Arrange
        var sender = new FakeEmailSender();
        string wrongCode;
        await using (var setupDb = Db())
        {
            var user = await setupDb.TblUsers.FirstAsync(existing => existing.UserId == _userId);
            var email = new Email(new ReplaceRenderer(), sender, "no-reply@chronon.local", "Chronon");
            var otpService = new OtpService(setupDb, email, NullLogger<OtpService>.Instance);
            var issued = await otpService.IssueAsync(user, OtpPurpose.ResetPassword);
            Assert.True(issued.IsSuccess);
            var match = Regex.Match(sender.SentEmails[0].Body, @"\b\d{6}\b");
            wrongCode = match.Value == "000000" ? "111111" : "000000";
        }

        // Act
        var tasks = Enumerable.Range(0, 10).Select(async _ =>
        {
            await using var concurrentDb = Db();
            var user = await concurrentDb.TblUsers.FirstAsync(existing => existing.UserId == _userId);
            var email = new Email(new ReplaceRenderer(), new FakeEmailSender(), "no-reply@chronon.local", "Chronon");
            var otpService = new OtpService(concurrentDb, email, NullLogger<OtpService>.Instance);
            return await otpService.VerifyAsync(user, OtpPurpose.ResetPassword, wrongCode);
        });
        var results = await Task.WhenAll(tasks);

        // Assert
        Assert.All(results, result => Assert.True(result.IsFailure));
        Assert.Contains(results, result => result.ErrorType == ErrorType.Locked);

        await using var verifyDb = Db();
        var otpRow = await verifyDb.TblOtpcodes.SingleAsync(row => row.UserId == _userId);
        var updatedUser = await verifyDb.TblUsers.SingleAsync(existing => existing.UserId == _userId);
        Assert.Equal(5, otpRow.FailedAttempts);
        Assert.NotNull(updatedUser.LockoutEnd);
    }

    [PostgresFact]
    [Trait("Category", "security")]
    public async Task ResetPassword_ValidCode_UpdatesPasswordAndRevokesTokensAtomically()
    {
        // Arrange
        var config = BuildJwtConfig();
        var sender = new FakeEmailSender();
        string resetCode;
        string activeRefreshToken;
        await using (var setupDb = Db())
        {
            var user = await setupDb.TblUsers.FirstAsync(existing => existing.UserId == _userId);
            user.PasswordHash = BCrypt.Net.BCrypt.HashPassword("OldPass!123");
            await setupDb.SaveChangesAsync();

            var auth = new AuthService(setupDb, new TokenService(config), config);
            var session = await auth.CreateSessionAsync(user);
            activeRefreshToken = session.Data!.RefreshToken;

            var email = new Email(new ReplaceRenderer(), sender, "no-reply@chronon.local", "Chronon");
            var otpService = new OtpService(setupDb, email, NullLogger<OtpService>.Instance);
            var issued = await otpService.IssueAsync(user, OtpPurpose.ResetPassword);
            Assert.True(issued.IsSuccess);
            resetCode = Regex.Match(sender.SentEmails[0].Body, @"\b\d{6}\b").Value;
        }

        // Act
        Result resetResult;
        await using (var actDb = Db())
        {
            var email = new Email(new ReplaceRenderer(), new FakeEmailSender(), "no-reply@chronon.local", "Chronon");
            var otpService = new OtpService(actDb, email, NullLogger<OtpService>.Instance);
            var handler = new ResetPasswordHandler(actDb, otpService);
            resetResult = await handler.Handle(new ResetPasswordRequest
            {
                Email = "o@x.y",
                Code = resetCode,
                NewPassword = "NewStrongPassword!99",
                ConfirmPassword = "NewStrongPassword!99"
            }, CancellationToken.None);
        }

        // Assert
        Assert.True(resetResult.IsSuccess, resetResult.Message);
        await using var checkDb = Db();
        var authAfter = new AuthService(checkDb, new TokenService(config), config);
        var oldRefresh = await authAfter.RefreshTokenAsync(new RefreshTokenRequest { RefreshToken = activeRefreshToken });
        Assert.True(oldRefresh.IsFailure);
    }
}
