using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Repositories.Repositories;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchLabel.Services.WorkTasks;

public static class CoordinationRules
{
    // Exclusive deadlines at midnight in Vietnam. The start date counts as day one.
    public static DateTimeOffset[] StageEnds(DateOnly start, params int[] days)
    {
        if (days.Any(d => d <= 0) || days.Sum(d => (long)d) > DateOnly.MaxValue.DayNumber - start.DayNumber)
            throw Invalid("Số ngày từng giai đoạn phải dương và nằm trong phạm vi lịch.");
        var end = StartOfDay(start);
        return days.Select(d => end = end.AddDays(d)).ToArray();
    }

    static DateTimeOffset StartOfDay(DateOnly start) => start == DateOnly.MinValue
        ? throw Invalid("Ngày bắt đầu nằm ngoài phạm vi giờ Việt Nam.")
        : VietnamTime.StartOfDay(start);

    public static void SetRecording(WorkTask t, RecordingSchedule s, DateTimeOffset now)
    {
        if (t.TaskType != TaskType.Recording || s.ReserveUntil == null)
            throw Invalid("Cần đủ năm mốc của nhiệm vụ ghi âm.");
        var ends = Check(t, s.Version, now,
            [s.RecordingUntil, s.ReviewUntil, s.RetakeUntil, s.FinalReviewUntil, s.ReserveUntil.Value],
            [t.RecordingUntil, t.ReviewUntil, t.RetakeUntil, t.FinalReviewUntil, t.ReserveUntil]);
        t.RecordingUntil = ends[0];
        t.ReviewUntil = ends[1];
        t.RetakeUntil = ends[2];
        t.FinalReviewUntil = ends[3];
        t.ReserveUntil = t.Deadline = ends[4];
        t.CoordinationStage ??= "Recording";
        t.Version++;
    }

    public static void SetContribution(WorkTask t, ContributionSchedule s, DateTimeOffset now)
    {
        if (t.TaskType != TaskType.Contribution) throw Invalid("Cần nhiệm vụ đóng góp.");
        var ends = Check(t, s.Version, now, [s.WriteUntil, s.ReviewUntil], [t.WriteUntil, t.ReviewUntil]);
        t.WriteUntil = ends[0];
        t.ReviewUntil = t.Deadline = ends[1];
        t.CoordinationStage ??= "Contribution";
        t.Version++;
    }

    static DateTimeOffset[] Check(WorkTask t, long? version, DateTimeOffset now,
        DateTimeOffset[] ends, DateTimeOffset?[] previous)
    {
        if (t.ParentTaskId != null || t.Status != WorkTaskStatus.InProgress)
            throw Invalid("Chỉ đặt lịch trên nhiệm vụ gốc đang thực hiện.");
        if (version.HasValue && version != t.Version)
            throw new ConflictException("stale_version", "Tải lại lịch mới nhất.");
        var first = t.CoordinationStage switch
        {
            "Review" => 1,
            "Retake" => 2,
            "Reserve" => 4,
            _ => 0
        };
        for (int i = 0; i < ends.Length; i++)
        {
            ends[i] = ends[i].ToUniversalTime().AddTicks(-(ends[i].Ticks % 10));
            if ((i > 0 && ends[i] <= ends[i - 1]) ||
                (i == 0 && t.StartDate is { } date && ends[i] <= StartOfDay(date)) ||
                (ends[i] != previous[i] && (i < first || ends[i] <= now || previous[i] <= now || ends[i] < previous[i])))
                throw Invalid("Các hạn phải tăng dần, chỉ được gia hạn trước khi hết hạn.");
        }
        return ends;
    }

    public static DateTimeOffset? Until(WorkTask t) => t.CoordinationStage switch
    {
        "Recording" => t.RecordingUntil,
        "Contribution" => t.WriteUntil,
        "Review" => t.ReviewUntil,
        "Retake" => t.FinalReviewUntil,
        "Reserve" => t.ReserveUntil,
        _ => null
    };

    public static bool Complete(TaskType type, CoordinationTotals p) =>
        p.PendingReview == 0 && (type == TaskType.Contribution
            ? p.Submitted >= p.TargetQty && p.Reviewed == p.Submitted
            : p.Approved >= p.TargetQty);

    // The worker checks deadlines before calling Execute. A manual advance uses
    // the same ordered transitions without needing to wait for the deadline.
    public static string Next(WorkTask task, CoordinationTotals progress) =>
        (task.TaskType, task.CoordinationStage) switch
        {
            (TaskType.Recording, "Recording") or (TaskType.Contribution, "Contribution") => "Review",
            (TaskType.Recording, "Review") => "Retake",
            (TaskType.Recording, "Retake") => "Reserve",
            (TaskType.Recording, "Reserve") or (TaskType.Contribution, "Review")
                when Complete(task.TaskType, progress) => "Finished",
            _ => throw new ConflictException("stage_incomplete",
                $"Chưa thể chuyển bước. Còn {progress.PendingReview} chờ duyệt, thiếu {progress.MissingQty}.")
        };

    public static UnprocessableException Invalid(string message) => new("invalid_coordination", message);
}
