using System.Data.Common;
using ACST.Database.ApplicationDbContextModels.Models;
using ACST.Domain.DTOs.Auth;
using ACST.Domain.Features.Auth.External;
using ACST.Domain.Features.Auth.Otp;
using ACST.Shared;
using FluentEmail.Core;
using FluentEmail.Core.Defaults;
using FluentEmail.Core.Interfaces;
using FluentEmail.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;

namespace ACST.Domain.Tests.Features.Auth;

public sealed class ExternalLoginPostgresTests : PostgresTestBase
{
    #region Schema Upgrade

    [PostgresFact]
    public async Task Upgrade_RunAgainWithExistingLink_KeepsTheLink()
    {
        // Arrange
        await using var db = Db();
        await db.Database.ExecuteSqlAsync($"""INSERT INTO public."TblUserExternalLogin" ("Provider", "SubjectId", "UserId") VALUES ('Google', 'subject-1', {_userId})""");

        // Act
        await RunUpgradeAsync(db);

        // Assert
        var linkedUserId = await db.Database.SqlQuery<int>($"""SELECT "UserId" AS "Value" FROM public."TblUserExternalLogin" WHERE "SubjectId" = 'subject-1'""").SingleAsync();
        Assert.Equal(_userId, linkedUserId);
    }

    [PostgresFact]
    public async Task Upgrade_MixedCaseAndPaddedEmail_IsNormalized()
    {
        // Arrange
        await using var db = Db();
        await RemoveEmailRuleAsync(db);
        var user = await AddUserAsync(db, "  Old.Student@Example.COM ");

        // Act
        await RunUpgradeAsync(db);

        // Assert
        var email = await db.TblUsers.AsNoTracking().Where(existing => existing.UserId == user.UserId).Select(existing => existing.Email).SingleAsync();
        Assert.Equal("old.student@example.com", email);
    }

    [PostgresFact]
    public async Task Upgrade_DuplicateActiveEmails_StopsAndChangesNoAccount()
    {
        // Arrange
        await using var db = Db();
        await RemoveEmailRuleAsync(db);
        var first = await AddUserAsync(db, "Same@Example.com");
        var second = await AddUserAsync(db, "same@example.com");
        var unrelated = await AddUserAsync(db, "Other@Example.com");

        // Act
        var error = await Assert.ThrowsAsync<PostgresException>(() => RunUpgradeAsync(db));

        // Assert
        Assert.Contains(first.UserId.ToString(), error.MessageText);
        Assert.Contains(second.UserId.ToString(), error.MessageText);
        Assert.DoesNotContain("example.com", error.MessageText, StringComparison.OrdinalIgnoreCase);
        var emails = await db.TblUsers.AsNoTracking()
            .Where(existing => existing.UserId == first.UserId || existing.UserId == unrelated.UserId)
            .OrderBy(existing => existing.UserId)
            .Select(existing => existing.Email)
            .ToListAsync();
        Assert.Equal(["Same@Example.com", "Other@Example.com"], emails);
    }

    [PostgresFact]
    public async Task ActiveEmail_CaseAndSpaceVariant_IsRefused()
    {
        // Arrange
        await using var db = Db();

        // Act
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => AddUserAsync(db, " O@X.Y "));

        // Assert
        var postgresError = Assert.IsType<PostgresException>(error.InnerException);
        Assert.Equal("ux_tbluser_email_active", postgresError.ConstraintName);
    }

    [PostgresFact]
    public async Task DeletedAccountEmail_CanBeUsedAgain()
    {
        // Arrange
        await using var db = Db();
        await db.TblUsers.Where(existing => existing.UserId == _userId).ExecuteUpdateAsync(setters => setters.SetProperty(existing => existing.DeleteFlag, true));

        // Act
        var replacement = await AddUserAsync(db, "o@x.y");

        // Assert
        Assert.NotEqual(_userId, replacement.UserId);
    }

    #endregion

    #region Google Sign-In

    [PostgresFact]
    [Trait("Category", "security")]
    public async Task GoogleSignIn_FiveParallelFirstSignIns_CreateOneAccountAndAllSucceed()
    {
        // Arrange
        var identity = new ExternalIdentity("subject-new", "new@example.com", "New Student");

        // Act
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => GoogleSignInAsync(identity)));

        // Assert
        Assert.All(results, result => Assert.True(result.IsSuccess, result.Message));
        await using var db = Db();
        var user = await db.TblUsers.Include(existing => existing.TblUserExternalLogins).SingleAsync(existing => existing.Email == "new@example.com");
        Assert.Single(user.TblUserExternalLogins);
    }

    [PostgresFact]
    public async Task GoogleSignIn_DeletedAccount_IsNotRevivedAndItsLinkMovesToTheNewAccount()
    {
        // Arrange
        var identity = new ExternalIdentity("subject-old", "gone@example.com", "Gone Student");
        await GoogleSignInAsync(identity);
        await using var db = Db();
        var deletedUserId = await db.TblUsers.Where(existing => existing.Email == "gone@example.com").Select(existing => existing.UserId).SingleAsync();
        await db.TblUsers.Where(existing => existing.UserId == deletedUserId).ExecuteUpdateAsync(setters => setters.SetProperty(existing => existing.DeleteFlag, true));

        // Act
        var result = await GoogleSignInAsync(identity);

        // Assert
        Assert.True(result.IsSuccess, result.Message);
        var newUserId = await db.TblUsers.Where(existing => existing.Email == "gone@example.com" && existing.DeleteFlag != true).Select(existing => existing.UserId).SingleAsync();
        var link = await db.TblUserExternalLogins.AsNoTracking().SingleAsync(existing => existing.SubjectId == "subject-old");
        Assert.NotEqual(deletedUserId, newUserId);
        Assert.Equal(newUserId, link.UserId);
    }

    #endregion

    #region Simultaneous Registration

    [PostgresFact]
    [Trait("Category", "security")]
    public async Task GoogleSignIn_AgainstNewRegistrationForTheSameEmail_LeavesOneGoogleOnlyAccount()
    {
        // Arrange
        var identity = new ExternalIdentity("subject-race", "race@example.com", "Race Student");

        // Act
        var registration = RegisterAsync("race@example.com", "Squatter!123");
        var google = GoogleSignInAsync(identity);
        await Task.WhenAll(registration, google);

        // Assert
        Assert.True((await google).IsSuccess, (await google).Message);
        await using var db = Db();
        var user = await db.TblUsers.Include(existing => existing.TblUserExternalLogins).SingleAsync(existing => existing.Email == "race@example.com");
        Assert.True(user.IsEmailVerified);
        Assert.Null(user.PasswordHash);
        Assert.Single(user.TblUserExternalLogins);
    }

    [PostgresFact]
    public async Task Register_FiveParallelNewRegistrationsForOneEmail_CreateOneAccountWithoutAnUnexpectedError()
    {
        // Arrange
        const string email = "twice@example.com";

        // Act
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => RegisterAsync(email, "SamePass!123")));

        // Assert
        Assert.Contains(results, result => result.IsSuccess);
        Assert.All(results.Where(result => result.IsFailure), result => Assert.StartsWith("Please wait", result.Message));
        await using var db = Db();
        Assert.Equal(1, await db.TblUsers.CountAsync(existing => existing.Email == email));
    }

    [PostgresFact]
    [Trait("Category", "security")]
    public async Task Register_GoogleLinksWhileTheRepeatEmailIsSending_StoresNoPassword()
    {
        // Arrange
        await using var db = Db();
        var pending = new TblUser { Email = "slow@example.com", PasswordHash = "first-hash", IsEmailVerified = false };
        db.Add(pending);
        await db.SaveChangesAsync();
        var identity = new ExternalIdentity("subject-slow", "slow@example.com", "Slow Student");

        // Act
        var result = await RegisterAsync("slow@example.com", "Squatter!123", whileSending: () => GoogleSignInAsync(identity));

        // Assert
        Assert.Equal("Email is already registered.", result.Message);
        var user = await db.TblUsers.AsNoTracking().SingleAsync(existing => existing.UserId == pending.UserId);
        Assert.True(user.IsEmailVerified);
        Assert.Null(user.PasswordHash);
    }

    [PostgresFact]
    [Trait("Category", "security")]
    public async Task Register_AccountVerifiedAfterThePasswordIsHashed_StoresNoPassword()
    {
        // Arrange
        await using var db = Db();
        var pending = new TblUser { Email = "late@example.com", PasswordHash = "first-hash", IsEmailVerified = false };
        db.Add(pending);
        await db.SaveChangesAsync();
        var verifyLate = new BeforeUserUpdate(() => db.TblUsers.Where(existing => existing.UserId == pending.UserId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(existing => existing.IsEmailVerified, true)));

        // Act
        var result = await RegisterAsync("late@example.com", "Squatter!123", interceptors: verifyLate);

        // Assert
        Assert.True(verifyLate.HasRun);
        Assert.Equal("Email is already registered.", result.Message);
        Assert.Equal("first-hash", await db.TblUsers.Where(existing => existing.UserId == pending.UserId).Select(existing => existing.PasswordHash).SingleAsync());
    }

    #endregion

    #region Helpers

    private async Task<Result<RegisterResponse>> RegisterAsync(string email, string password, Func<Task>? whileSending = null, params IInterceptor[] interceptors)
    {
        await using var db = Db(interceptors);
        var fluentEmail = new Email(new ReplaceRenderer(), new CallbackEmailSender(whileSending), "no-reply@chronon.local", "Chronon");
        var handler = new RegisterHandler(db, new OtpService(db, fluentEmail, NullLogger<OtpService>.Instance));
        return await handler.Handle(new RegisterRequest { Email = email, FullName = "Manual Student", Password = password, ConfirmPassword = password }, CancellationToken.None);
    }

    private sealed class CallbackEmailSender(Func<Task>? whileSending) : ISender
    {
        public SendResponse Send(IFluentEmail email, CancellationToken? token = null) => SendAsync(email, token).GetAwaiter().GetResult();

        public async Task<SendResponse> SendAsync(IFluentEmail email, CancellationToken? token = null)
        {
            await (whileSending?.Invoke() ?? Task.CompletedTask);
            return new SendResponse();
        }
    }

    // Runs just before the statement that stores the password, which is the last moment another request can verify the account.
    private sealed class BeforeUserUpdate(Func<Task> action) : DbCommandInterceptor
    {
        public bool HasRun { get; private set; }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await RunAsync(command);
            return result;
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            await RunAsync(command);
            return result;
        }

        private async Task RunAsync(DbCommand command)
        {
            if (!HasRun && command.CommandText.Contains("UPDATE") && command.CommandText.Contains("\"PasswordHash\""))
            {
                HasRun = true;
                await action();
            }
        }
    }

    private async Task<Result<LoginResponse>> GoogleSignInAsync(ExternalIdentity identity)
    {
        await using var db = Db();
        return await ExternalLoginTestKit.BuildHandler(db, new FakeExternalAuthProvider("Google") { Identity = identity }).SignInAsync("Google", "credential");
    }

    private static async Task RunUpgradeAsync(AppDbContext db) =>
        await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "db.sql")));

    private static Task RemoveEmailRuleAsync(AppDbContext db) =>
        db.Database.ExecuteSqlAsync($"DROP INDEX IF EXISTS public.ux_tbluser_email_active");

    private static async Task<TblUser> AddUserAsync(AppDbContext db, string email)
    {
        var user = new TblUser { Email = email, IsEmailVerified = true };
        db.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    #endregion
}
