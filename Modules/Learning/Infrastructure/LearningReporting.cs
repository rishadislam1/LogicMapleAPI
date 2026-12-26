using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Learning.Infrastructure;

/// <summary>Counts only. Learner identities and answers are never returned.</summary>
public sealed class LearningReporting(LearningDb db)
{
    public async Task<(string Area, string Metric, string Detail, decimal Value)[]> Report(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var enrolled = db.Set<Enrollment>().AsNoTracking();
        var total = await enrolled.CountAsync(ct);
        var finished = await enrolled.CountAsync(x => x.Completed == x.Total, ct);
        return
        [
            ("completion", "enrolments", "all time", total),
            ("completion", "completed", "all time", finished),
            ("completion", "completion-percent", "completed of enrolments", total == 0 ? 0 : Math.Round(finished * 100m / total, 1)),
            ("completion", "certificates", "issued in range", await db.Set<Award>().CountAsync(x => x.Issued >= @from && x.Issued < to && x.RevokedBy == null, ct)),
            ("engagement", "active-enrolments", "progress saved in range", await enrolled.CountAsync(x => x.Updated >= @from && x.Updated < to, ct))
        ];
    }
}
