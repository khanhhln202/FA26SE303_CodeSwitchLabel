using CodeSwitchLabel.Repositories.Entities;
using Microsoft.EntityFrameworkCore;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Repositories.Repositories;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Audio;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;

namespace CodeSwitchLabel.Services.Implementations;

/// <summary>
/// Gói câu cố định của Speaker: task_script đã ghim theo từng người, không còn hàng đợi
/// ghi âm. Câu vẫn thuộc đúng Speaker dù họ bỏ qua, báo lỗi hay đã thu xong.
/// </summary>
public class ScriptAssignmentService(
    ITaskRepository taskRepository,
    ISystemConfigService config, CodeSwitchLabelDbContext db) : IScriptAssignmentService
{
    public async Task<SpeakerTaskScriptListDto> GetPackageAsync(
        long speakerId, long taskId, CancellationToken ct = default)
    {
        await EnsureTaskAssignedAsync(taskId, speakerId, ct);

        var row = await taskRepository.GetRowAsync(taskId, ct)
                  ?? throw new NotFoundException("task_not_found", $"Không tìm thấy task #{taskId}.");

        var items = await taskRepository.GetSpeakerPackageItemsAsync(taskId, speakerId, ct);
        var guidance = await GuidanceAsync(ct);

        var package = items.Select(item => ToItem(item, speakerId)).ToList();
        if (row.ChildKind == "Retake" && row.ParentTaskId is long root)
        {
            var ids = items.Select(i => i.ScriptId).ToArray();
            var rejected = await db.Recordings.AsNoTracking()
                .Where(r => r.TaskId == root && r.SpeakerId == speakerId && ids.Contains(r.ScriptId) &&
                    r.Status == RecordingStatus.Rejected)
                .OrderByDescending(r => r.RecordedAt).ThenByDescending(r => r.RecordingId)
                .Select(r => new { r.ScriptId, r.SentenceVariant, r.DiscardNote,
                    Reviews = r.Reviews.Where(v => v.Decision == ReviewDecision.Rejected)
                        .SelectMany(v => v.RejectionReasons.Select(reason =>
                            new RetakeFeedback(reason.Reason.ReasonCode, v.Comment))).ToList() })
                .ToListAsync(ct);
            var feedback = rejected.DistinctBy(r => (r.ScriptId, r.SentenceVariant))
                .GroupBy(r => r.ScriptId).ToDictionary(g => g.Key, g =>
                    g.SelectMany(r => r.DiscardNote == null ? r.Reviews : DiscardReasons(r.DiscardNote))
                        .Distinct().ToList());
            package = package.Select(i => i with { RetakeReasons = feedback.GetValueOrDefault(i.ScriptId) ?? [] }).ToList();
        }

        return new SpeakerTaskScriptListDto(
            taskId,
            row.Description,
            row.Deadline,
            guidance,
            package, row.ParentTaskId,row.ChildKind,row.Stage);
    }

    // RejectAudio stores "code1, code2 — comment" instead of a review vote.
    private static List<RetakeFeedback> DiscardReasons(string note)
    {
        var parts = note.Split(" — ", 2);
        return parts[0].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(code => new RetakeFeedback(code, parts.ElementAtOrDefault(1))).ToList();
    }

    public async Task SetPronunciationFlagAsync(
        long speakerId, long taskId, string scriptId, bool flagged, CancellationToken ct = default)
    {
        await using var transaction = await taskRepository.BeginTransactionAsync(ct);
        await taskRepository.GetForUpdateAsync(taskId, ct);
        await EnsureTaskAssignedAsync(taskId, speakerId, ct);
        var item = await taskRepository.GetSpeakerPackageItemAsync(taskId, scriptId, speakerId, ct);
        if (item is null || item.Status is TaskScriptStatus.Buffer or TaskScriptStatus.Rejected)
        {
            throw new NotFoundException("task_item_not_found",
                $"Cặp câu {scriptId} không có trong gói của bạn ở task #{taskId}.");
        }

        item.PronunciationFlagged = flagged;
        await taskRepository.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
    }

    public async Task<NextScriptDto?> GetNextAsync(
        long speakerId, long? taskId, IReadOnlyCollection<string>? exclude = null,
        CancellationToken ct = default)
    {
        // Không còn hàng đợi chung để phát câu ngoài task. Màn hình luôn chọn nhiệm vụ trước.
        if (!taskId.HasValue) return null;

        await EnsureTaskAssignedAsync(taskId.Value, speakerId, ct);

        var excludedSet = exclude is { Count: > 0 }
            ? exclude.ToHashSet(StringComparer.Ordinal)
            : [];

        var items = await taskRepository.GetSpeakerPackageItemsAsync(taskId.Value, speakerId, ct);

        var item = items
            .Where(ts => ts.Status is TaskScriptStatus.Pending or TaskScriptStatus.Skipped)
            .Where(ts => !excludedSet.Contains(ts.ScriptId))
            .Where(ts => ActiveVariants(ts, speakerId).Count < 2)
            // Câu chưa thu trước, câu đã bỏ qua sau — bỏ qua chỉ để lùi lại, không mất việc.
            .OrderBy(ts => ts.Status == TaskScriptStatus.Pending ? 0 : 1)
            .ThenBy(ts => ts.IncludedAt)
            .ThenBy(ts => ts.TaskScriptId)
            .FirstOrDefault();

        if (item is null) return null;

        var script = item.Script;
        var mine = script.Recordings.Where(r => r.SpeakerId == speakerId).ToList();

        return new NextScriptDto(
            script.ScriptId,
            script.CsContent,
            CodeSwitchText.Strip(script.CsContent),
            script.ViContent,
            CodeSwitchText.Strip(script.ViContent),
            script.Domain,
            script.WordCount,
            script.EnWordCount,
            RemainingVariants(script, mine),
            await GuidanceAsync(ct),
            ScriptPairRules.ToAlignment(script.Words),
            script.SemanticWarning);
    }

    public async Task<NextScriptDto?> SkipAsync(
        long speakerId, string scriptId, long? taskId, CancellationToken ct = default)
    {
        if (!taskId.HasValue)
        {
            throw new UnprocessableException(
                "task_required", "Bỏ qua câu phải chỉ định task thu âm đang làm.");
        }

        await EnsureTaskAssignedAsync(taskId.Value, speakerId, ct);

        var item = await taskRepository.GetSpeakerPackageItemAsync(
                       taskId.Value, scriptId, speakerId, ct)
                   ?? throw new NotFoundException(
                       "task_item_not_found",
                       $"Cặp câu {scriptId} không có trong gói của bạn ở task #{taskId}.");

        if (item.Status == TaskScriptStatus.Reported)
        {
            throw new ConflictException(
                "item_reported",
                $"Cặp câu {scriptId} đang chờ Reviewer xử lý báo lỗi nên chưa bỏ qua được.");
        }

        if (item.Status is TaskScriptStatus.Completed or TaskScriptStatus.Rejected or TaskScriptStatus.Buffer
            || ActiveVariants(item, speakerId).Count == 2)
        {
            throw new ConflictException(
                "item_already_recorded",
                $"Cặp câu {scriptId} đã thu đủ nên không bỏ qua được. Dùng thu lại nếu muốn thay bản cũ.");
        }

        if (item.Status != TaskScriptStatus.Skipped)
        {
            item.Status = TaskScriptStatus.Skipped;
            await taskRepository.SaveChangesAsync(ct);
        }

        return await GetNextAsync(speakerId, taskId, [scriptId], ct);
    }

    private async Task EnsureTaskAssignedAsync(
        long taskId, long speakerId, CancellationToken ct)
    {
        if (!await taskRepository.IsActiveTaskOfAsync(taskId, speakerId, TaskType.Recording, ct))
        {
            throw new ForbiddenException(
                "task_not_recordable", $"Task #{taskId} không phải task thu âm đang giao cho bạn.");
        }
    }

    private SpeakerTaskScriptItemDto ToItem(TaskScript item, long speakerId)
    {
        var script = item.Script;
        var variants = ActiveVariants(item, speakerId);

        var status = item.Status switch
        {
            TaskScriptStatus.Reported => SpeakerScriptStatus.Reported,
            TaskScriptStatus.Skipped => SpeakerScriptStatus.Skipped,
            _ when variants.Count == 2 => SpeakerScriptStatus.Recorded,
            _ => SpeakerScriptStatus.Pending
        };

        return new SpeakerTaskScriptItemDto(
            item.TaskScriptId,
            script.ScriptId,
            status,
            script.CsContent,
            CodeSwitchText.Strip(script.CsContent),
            script.ViContent,
            CodeSwitchText.Strip(script.ViContent),
            script.Domain,
            script.WordCount,
            script.EnWordCount,
            ScriptPairRules.ToAlignment(script.Words),
            script.SemanticWarning,
            [
                TakeOf(variants, SentenceVariant.CodeSwitching),
                TakeOf(variants, SentenceVariant.PureVietnamese)
            ],
            item.PronunciationFlagged);
    }

    private static SpeakerTakeDto TakeOf(
        IReadOnlyDictionary<SentenceVariant, Recording> active, SentenceVariant variant) =>
        active.TryGetValue(variant, out var take)
            ? new SpeakerTakeDto(variant, take.RecordingId, take.Status, take.RecordedAt)
            : new SpeakerTakeDto(variant, null, null, null);

    /// <summary>
    /// Bản đang hiệu lực của từng biến thể cho CHÍNH Speaker này. Bản bị từ chối/trượt QC
    /// không tính — Speaker phải thu lại.
    /// </summary>
    private static Dictionary<SentenceVariant, Recording> ActiveVariants(
        TaskScript item, long speakerId) =>
        item.Script.Recordings
            .Where(r => r.SpeakerId == speakerId &&
                        r.Status is RecordingStatus.PendingReview or RecordingStatus.Approved)
            .GroupBy(r => r.SentenceVariant)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(r => r.RecordedAt).First());

    private static IReadOnlyList<SentenceVariant> RemainingVariants(
        Script script, IReadOnlyList<Recording> mine)
    {
        var done = mine
            .Where(r => r.Status is RecordingStatus.PendingReview or RecordingStatus.Approved)
            .Select(r => r.SentenceVariant)
            .ToHashSet();

        return [.. new[] { SentenceVariant.CodeSwitching, SentenceVariant.PureVietnamese }
            .Where(v => !done.Contains(v))];
    }

    private async Task<RecordingGuidanceDto> GuidanceAsync(CancellationToken ct)
    {
        var qc = RecordingQcSettings.From(await config.GetAllAsync(ct));
        return new RecordingGuidanceDto(
            qc.MinDurationSec, qc.MaxDurationSec, qc.MaxLeadingSilenceSec, qc.MaxTrailingSilenceSec);
    }
}
