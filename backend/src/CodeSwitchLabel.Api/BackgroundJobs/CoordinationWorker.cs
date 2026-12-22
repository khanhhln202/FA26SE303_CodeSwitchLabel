using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Services.WorkTasks;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchLabel.Api.BackgroundJobs;

public sealed class CoordinationWorker(IServiceScopeFactory scopes, ILogger<CoordinationWorker> log, TimeProvider clock)
    : BackgroundService
{
    internal static IQueryable<long> DueRoots(CodeSwitchLabelDbContext db, DateTimeOffset now) =>
        db.WorkTasks.Where(t => t.Status == WorkTaskStatus.InProgress &&
        ((t.TaskType == TaskType.Recording &&
          (t.CoordinationStage == "Review" || t.CoordinationStage == "Retake" || t.CoordinationStage == "Reserve") &&
          db.ScriptProposals.Any(p => p.Status == ProposalStatus.Pending && p.ReviewTaskId == null &&
              p.Reports.Any(r => r.RootTaskId == t.TaskId))) ||
         (t.CoordinationStage == "Recording" && t.RecordingUntil <= now) ||
         (t.CoordinationStage == "Contribution" && t.WriteUntil <= now) ||
         (t.CoordinationStage == "Review" && t.TaskType == TaskType.Recording && t.ReviewUntil <= now) ||
         (t.CoordinationStage == "Retake" && t.FinalReviewUntil <= now) ||
         db.Rework.Any(r => r.RootTaskId == t.TaskId && r.State == "Assigned" &&
             db.WorkTasks.Any(c => c.TaskId == r.ChildTaskId && c.Deadline <= now))))
        .Select(t => t.TaskId);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30), clock);
        while (await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<CodeSwitchLabelDbContext>();
                var now = clock.GetUtcNow();
                var ids = await DueRoots(db, now).ToListAsync(ct);
                foreach (var id in ids)
                {
                    await using var job = scopes.CreateAsyncScope();
                    try { await job.ServiceProvider.GetRequiredService<CoordinationService>().Tick(id, ct); }
                    catch (Exception e) when (!ct.IsCancellationRequested) { log.LogError(e, "Lỗi điều phối {TaskId}", id); }
                }
            }
            catch (Exception e) when (!ct.IsCancellationRequested) { log.LogError(e, "Không đọc được lịch điều phối"); }
        }
    }
}
