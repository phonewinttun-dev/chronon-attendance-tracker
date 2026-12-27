using ACST.Database.ApplicationDbContextModels.Models;
using ACST.Domain.DTOs.ClassSession;

namespace ACST.Domain.Features.ClassSessions;

public sealed partial class ClassSessionService
{
    private async Task PersistUpdatedSessionAsync(
        TblSession session,
        UpdateClassSessionRequest request,
        CancellationToken cancellationToken)
    {
        session.ModuleId = request.ModuleId;
        session.SessionDate = request.SessionDate;
        session.StartDatetime = NormalizeToUtc(request.StartDatetime);
        session.EndDatetime = NormalizeToUtc(request.EndDatetime);
        session.Status = request.Status;

        await _context.SaveChangesAsync(cancellationToken);
    }

    private static DateTime NormalizeToUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };
}
