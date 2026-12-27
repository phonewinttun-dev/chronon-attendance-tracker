using ACST.Database.ApplicationDbContextModels.Models;
using ACST.Domain.DTOs.ClassSession;
using ACST.Domain.DTOs.RecurringSchedule;
using ACST.Domain.Features.ClassSessions;
using ACST.Domain.Features.GoogleCalendar;
using ACST.Domain.Features.RecurringSchedules;
using ACST.Domain.Features.Semesters;
using ACST.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ACST.Domain.Tests.Features.ClassSessions;

public sealed class SessionLifecyclePostgresTests : PostgresTestBase
{
    private static readonly DisabledGoogleCalendarService Calendar = new(NullLogger<DisabledGoogleCalendarService>.Instance);

    private ClassSessionService Sessions(AppDbContext db) => new(db, Calendar, NullLogger<ClassSessionService>.Instance, httpContextAccessor: TestUser.Accessor(_userId));

    // The semester runs from 5 January to 1 February 2026, which has four Mondays.
    private async Task<long> AddMondayScheduleAsync()
    {
        await using var db = Db();
        var schedule = new TblRecurringSchedule
        {
            Module = new TblModule { Name = "M", ModuleCode = "M", SemesterId = _semesterId, UserId = _userId },
            SemesterId = _semesterId,
            UserId = _userId,
            DayOfWeek = 1,
            StartTime = new(9, 0),
            EndTime = new(10, 0),
            IsActive = true
        };
        db.Add(schedule);
        await db.SaveChangesAsync();
        return schedule.Id;
    }

    private async Task<Result> GenerateAsync()
    {
        await using var db = Db();
        return await Sessions(db).GenerateSessionsAsync(new GenerateSessionsRequest { SemesterId = _semesterId });
    }

    [PostgresFact]
    public async Task Generate_SixCallsAtOnce_CreatesOneSetOfSessions()
    {
        // Arrange
        await AddMondayScheduleAsync();

        // Act
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => GenerateAsync()));

        // Assert
        Assert.All(results, result => Assert.True(result.IsSuccess || result.ErrorType == ErrorType.Conflict, result.Message));
        await using var check = Db();
        Assert.Equal(4, await check.TblSessions.CountAsync(s => !s.IsDeleted));
    }

    [PostgresFact]
    public async Task Generate_MyanmarPublicHolidayInPostgres_TagsIndependenceDayAsHoliday()
    {
        // Arrange: Mondays are 2026-12-28, 2027-01-04 (Independence Day), 2027-01-11
        await AddMondayScheduleAsync();
        await using var db = Db();
        var semester = await db.TblSemesters.SingleAsync();
        semester.StartDate = new DateOnly(2026, 12, 28);
        semester.EndDate = new DateOnly(2027, 1, 11);
        await db.SaveChangesAsync();

        // Act
        var result = await GenerateAsync();

        // Assert
        Assert.True(result.IsSuccess, result.Message);
        await using var check = Db();
        var sessions = await check.TblSessions.Where(session => !session.IsDeleted).OrderBy(session => session.SessionDate).ToListAsync();
        Assert.Equal(3, sessions.Count);
        Assert.Equal("Not Marked", sessions.Single(session => session.SessionDate == new DateOnly(2026, 12, 28)).Status);
        Assert.Equal("Holiday", sessions.Single(session => session.SessionDate == new DateOnly(2027, 1, 4)).Status);
        Assert.Equal("Not Marked", sessions.Single(session => session.SessionDate == new DateOnly(2027, 1, 11)).Status);
    }

    [PostgresFact]
    public async Task UpdateSchedule_NewWeekday_WorksWithRetryStrategyAndKeepsPastSessions()
    {
        // Arrange
        var scheduleId = await AddMondayScheduleAsync();
        await using var db = Db();
        var semester = await db.TblSemesters.SingleAsync();
        semester.EndDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30));
        semester.StartDate = semester.EndDate.AddDays(-60);
        await db.SaveChangesAsync();
        await GenerateAsync();
        var service = new RecurringScheduleService(db, Sessions(db), Calendar, TestUser.Accessor(_userId));

        // Act
        var result = await service.UpdateScheduleAsync(scheduleId, new UpdateRecurringScheduleRequest { DayOfWeek = 2, StartTime = new(9, 0), EndTime = new(10, 0) });

        // Assert
        Assert.True(result.IsSuccess, result.Message);
        await using var check = Db();
        var now = DateTime.UtcNow;
        var active = await check.TblSessions.Where(s => !s.IsDeleted).ToListAsync();
        Assert.All(active.Where(s => s.StartDatetime > now), s => Assert.Equal(DayOfWeek.Tuesday, s.SessionDate.DayOfWeek));
        Assert.Contains(active, s => s.StartDatetime > now);
        Assert.Contains(active, s => s.SessionDate.DayOfWeek == DayOfWeek.Monday);
    }

    [PostgresFact]
    public async Task DeleteSemester_FailureHalfway_LeavesEverythingUnchanged()
    {
        // Arrange
        await AddMondayScheduleAsync();
        await GenerateAsync();
        await using var db = Db(new FailOnce(new InvalidOperationException("boom")));

        // Act
        var result = await new SemesterService(db, Calendar, TestUser.Accessor(_userId)).DeleteSemesterAsync(_semesterId);

        // Assert
        Assert.Equal(ErrorType.SystemError, result.ErrorType);
        await using var check = Db();
        Assert.False((await check.TblSemesters.SingleAsync()).IsDeleted);
        Assert.False((await check.TblModules.SingleAsync()).IsDeleted);
        Assert.Equal(4, await check.TblSessions.CountAsync(s => !s.IsDeleted));
    }
}
