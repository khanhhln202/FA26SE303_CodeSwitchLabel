using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Repositories;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;

namespace CodeSwitchLabel.Services.Implementations;

public class ScriptQueueService(
    IScriptQueueRepository queue,
    IScriptRepository scripts,
    ITaskRepository tasks,
    ISystemConfigService config,
    IScriptProposalService proposals) : IScriptQueueService
{
    public async Task<ScriptDetailDto?> ClaimNextForTextReviewAsync(
        long reviewerId, long? taskId, CancellationToken ct = default)
    {
        if (taskId.HasValue && !await tasks.IsActiveTaskOfAsync(taskId.Value, reviewerId, TaskType.Review, ct))
        {
            throw new ForbiddenException(
                "task_not_reviewable",
                $"Task #{taskId.Value} không phải task duyệt đang giao cho bạn.");
        }

        return await ClaimAsync(reviewerId, QueueStage.TextReview, taskId, ct);
    }

    public async Task<ScriptDetailDto?> ClaimNextForRecordingAsync(
        long speakerId, long? taskId, CancellationToken ct = default)
    {
        if (taskId.HasValue && !await tasks.IsAssignedToRecordingScopeAsync(taskId.Value, speakerId, ct))
        {
            throw new ForbiddenException(
                "task_not_recordable", $"Task #{taskId.Value} không phải task thu âm đang giao cho bạn.");
        }

        return await ClaimAsync(speakerId, QueueStage.Recording, taskId, ct);
    }

    private async Task<ScriptDetailDto?> ClaimAsync(
        long userId, QueueStage stage, long? taskId, CancellationToken ct)
    {
        var claim = await queue.ClaimNextAsync(userId, stage, taskId, ct);

        if (claim is null) return null;

        var script = await scripts.GetWithReviewsAsync(claim.ScriptId, ct);

        // Hàng đợi và bảng script lệch nhau thì nghĩa là dữ liệu bị sửa tay bên ngoài.
        // Trả null an toàn hơn là trả một câu không tồn tại cho client.
        return script is null ? null : script.ToDetail();
    }

    public async Task<bool> CanReviewAsync(string scriptId, long userId, CancellationToken ct = default)
    {
        var row = await queue.GetOpenRowAsync(scriptId, QueueStage.TextReview, ct);

        if (row is null) return false;

        if (row.Script.ContributionTaskId is { } contributionTaskId &&
            !await tasks.IsActiveTaskOfAsync(contributionTaskId, userId, TaskType.Contribution, ct) &&
            !await tasks.IsActiveReviewTaskForContributionAsync(contributionTaskId, userId, ct))
        {
            return false;
        }

        // Chưa gán lô nào thì ai cũng lấy được — đó là hàng đợi chung.
        if (row.TaskId is null) return true;

        return await tasks.IsActiveTaskOfAsync(row.TaskId.Value, userId, TaskType.Review, ct);
    }

    public async Task<PagedResult<ContributionReviewItemDto>> ListContributionsForReviewTaskAsync(
        long reviewerId, long reviewTaskId, ContributionSearchRequest request, CancellationToken ct = default)
    {
        if (!await tasks.IsActiveTaskOfAsync(reviewTaskId, reviewerId, TaskType.Review, ct))
            throw new ForbiddenException("task_not_reviewable", $"Task #{reviewTaskId} không phải task duyệt đang giao cho bạn.");

        var contributionTaskId = await tasks.GetContributionTaskIdForReviewTaskAsync(reviewTaskId, ct);
        if (!contributionTaskId.HasValue)
            throw new UnprocessableException("review_task_not_paired", $"Task #{reviewTaskId} không ghép với task đóng góp nào.");

        return await ListPendingContributionsAsync(
            reviewerId, request with { TaskId = contributionTaskId.Value }, ct);
    }

    public async Task<PagedResult<ContributionReviewItemDto>> ListPendingContributionsAsync(
        long reviewerId, ContributionSearchRequest request, CancellationToken ct = default)
    {
        if (request.TaskId is { } contributionTaskId &&
            !await tasks.IsActiveTaskOfAsync(contributionTaskId, reviewerId, TaskType.Contribution, ct) &&
            !await tasks.IsActiveReviewTaskForContributionAsync(contributionTaskId, reviewerId, ct))
        {
            throw new ForbiddenException(
                "task_not_contribution", $"Task #{contributionTaskId} không phải task đóng góp đang giao cho bạn.");
        }

        var (rows, total) = await queue.ListPendingContributionsAsync(
            request.Domain, request.TaskId, request.TaskId is null,
            request.Page, request.PageSize, ct);

        // Câu chưa chia lô thì ai cũng duyệt được; câu đã chia thì chỉ người nhận lô đó.
        // Hỏi một lần cho mỗi lô thay vì mỗi dòng: một trang thường chỉ chạm một hai lô.
        var cuaToi = new Dictionary<long, bool>();

        foreach (var taskId in rows.Where(r => r.TaskId is not null).Select(r => r.TaskId!.Value).Distinct())
        {
            cuaToi[taskId] = await tasks.IsActiveTaskOfAsync(taskId, reviewerId, TaskType.Review, ct);
        }

        var items = new List<ContributionReviewItemDto>(rows.Count);
        foreach (var row in rows)
        {
            var canReviewContributionTask = row.ContributionTaskId is null ||
                await tasks.IsActiveTaskOfAsync(row.ContributionTaskId.Value, reviewerId, TaskType.Contribution, ct) ||
                await tasks.IsActiveReviewTaskForContributionAsync(row.ContributionTaskId.Value, reviewerId, ct);
            items.Add(new ContributionReviewItemDto(
                row.ScriptId, row.CsContent, ScriptPairRules.SafeStrip(row.CsContent),
                row.ViContent, ScriptPairRules.SafeStrip(row.ViContent), row.Domain, row.CreatedAt,
                new ContributorDto(row.ContributorId, row.ContributorName),
                canReviewContributionTask && (row.TaskId is null || cuaToi[row.TaskId.Value])
                    ? ContributionBlocker.None
                    : ContributionBlocker.AssignedToOtherTask)
            { Comment = row.Comment });
        }

        // Lọc sau khi tính chặn: phân trang vẫn chạy trên toàn bộ câu chờ duyệt, nên tổng số
        // không đổi theo người xem. Trang có thể ngắn hơn pageSize — đó là chủ ý.
        if (request.OnlyReviewable)
        {
            items = [.. items.Where(i => i.CanReview)];
        }

        return new PagedResult<ContributionReviewItemDto>(items, request.Page, request.PageSize, total);
    }

    /// <summary>
    /// Lấy thống nhất cả hai loại chờ: câu đóng góp (contribution) và đề xuất báo lỗi (report).
    /// Không truyền taskId là hàng đợi tự do; taskId chỉ trả câu đóng góp của task đó.
    /// </summary>
    public async Task<PagedResult<PendingItemDto>> ListUnifiedPendingAsync(
        long reviewerId, string? type, string? domain, long? taskId,
        int page, int pageSize, CancellationToken ct = default)
    {
        var kind = (type ?? "all").Trim().ToLowerInvariant();
        if (kind is not ("all" or "contribution" or "report"))
            throw new UnprocessableException("invalid_type", "type phải là contribution, report hoặc all.");

        if (taskId.HasValue)
        {
            if (kind == "report")
                throw new UnprocessableException(
                    "report_not_task_contribution", "Báo lỗi được xử lý trong kho duyệt tự do, không thuộc task đóng góp.");
            if (!await tasks.IsActiveTaskOfAsync(taskId.Value, reviewerId, TaskType.Contribution, ct))
                throw new ForbiddenException(
                    "task_not_contribution", $"Task #{taskId} không phải task đóng góp đang giao cho bạn.");
        }

        var request = new PageRequest { Page = page, PageSize = pageSize };
        page = request.Page;
        pageSize = request.PageSize;
        var take = page * pageSize;
        var items = new List<PendingItemDto>();
        var total = 0;

        if (kind is "all" or "contribution")
        {
            var (rows, count) = await queue.ListPendingContributionsAsync(
                domain, taskId, taskId is null, 1, take, ct);
            total += count;
            var cuaToi = new Dictionary<long, bool>();
            foreach (var queueTaskId in rows.Where(r => r.TaskId is not null).Select(r => r.TaskId!.Value).Distinct())
                cuaToi[queueTaskId] = await tasks.IsActiveTaskOfAsync(
                    queueTaskId, reviewerId, TaskType.Review, ct);

            foreach (var row in rows)
            {
                var canReviewContributionTask = row.ContributionTaskId is null ||
                    taskId == row.ContributionTaskId ||
                    await tasks.IsActiveTaskOfAsync(
                        row.ContributionTaskId.Value, reviewerId, TaskType.Contribution, ct);
                var canReviewReviewTask = row.TaskId is null || cuaToi[row.TaskId.Value];
                items.Add(new PendingItemDto(
                    row.ScriptId, "contribution", "pending", row.CsContent, row.ViContent, row.Domain, row.CreatedAt,
                    new ContributorDto(row.ContributorId, row.ContributorName),
                    canReviewContributionTask && canReviewReviewTask
                        ? ContributionBlocker.None
                        : ContributionBlocker.AssignedToOtherTask)
                {
                    Comment = row.Comment,
                    TaskId = row.ContributionTaskId
                });
            }
        }

        if (taskId is null && (kind is "all" or "report"))
        {
            var result = await proposals.ListAsync(new ProposalQueueQuery
            {
                Kind = ProposalKind.Report,
                Domain = domain,
                FreePoolOnly = true,
                Page = 1,
                PageSize = take
            }, ct);
            total += result.Total;
            items.AddRange(result.Items.Select(p => new PendingItemDto(
                p.ScriptId, "report", p.Status.ToString().ToLowerInvariant(), p.Original.CsContent, p.Original.ViContent,
                p.Domain, p.CreatedAt, new ContributorDto(p.ProposerId, p.ProposerName), ContributionBlocker.None)
            { Comment = p.Comment }));
        }

        var pageItems = items.OrderBy(i => i.CreatedAt).ThenBy(i => i.ScriptId, StringComparer.Ordinal)
            .Skip((page - 1) * pageSize).Take(pageSize).ToList();
        return new PagedResult<PendingItemDto>(pageItems, page, pageSize, total);
    }

    public async Task<AssignTextBatchResult> ClaimTextBatchAsync(
        long taskId, long userId, int? count, CancellationToken ct = default)
    {
        var size = count ?? await config.GetIntAsync(ConfigKeys.TextReviewBatchSize, 100, ct);

        if (size < 1)
        {
            throw new UnprocessableException(
                "batch_size_invalid", "Số câu chia lô phải từ 1 trở lên.");
        }

        var task = await tasks.GetForUpdateAsync(taskId, ct)
                   ?? throw new NotFoundException("task_not_found", $"Không tìm thấy task #{taskId}.");

        if (task.TaskType != TaskType.Review)
        {
            throw new UnprocessableException(
                "not_a_review_task",
                $"Task #{taskId} là task {task.TaskType}. Chỉ task duyệt mới chia được lô câu văn bản.");
        }

        var already = (await tasks.GetOpenAssignmentsAsync(taskId, ct)).Any(a => a.UserId == userId);

        if (!already)
        {
            throw new ForbiddenException(
                "assignee_required",
                $"Người dùng #{userId} không nhận task #{taskId}. Giao lượt giao trước rồi hãy chia lô.");
        }

        var claimed = await queue.ClaimBatchAsync(taskId, userId, size, QueueStage.TextReview, ct);

        return new AssignTextBatchResult(taskId, size, claimed.Count, claimed);
    }

    public Task CompleteAsync(string scriptId, QueueStage stage, CancellationToken ct = default) =>
        queue.ReleaseAsync(scriptId, stage, QueueState.Done, ct: ct);

    /// <summary>
    /// Bỏ qua câu vừa lấy được nhưng không dùng được, và đẩy nó xuống CUỐI hàng đợi.
    ///
    /// Phải đẩy xuống cuối chứ không giữ chỗ cũ: hàng đợi xếp theo enqueued_at, nên
    /// trả về chỗ cũ là câu đó lại đứng đầu và bị claim lần sau — vòng lặp vô tận.
    /// </summary>
    public Task ReleaseAsync(string scriptId, QueueStage stage, CancellationToken ct = default) =>
        queue.ReleaseAsync(scriptId, stage, QueueState.Queued, deferToBack: true, ct);
    public Task RequeueAsync(string scriptId, QueueStage stage, CancellationToken ct = default) =>
        queue.RequeueAsync(scriptId, stage, ct);
    public Task<bool> ReleaseClaimOfAsync(
        string scriptId, QueueStage stage, long userId, CancellationToken ct = default) =>
        queue.ReleaseClaimOfAsync(scriptId, stage, userId, ct);

    public Task<QueueStatsDto> GetStatsAsync(QueueStage stage, CancellationToken ct = default) =>
        queue.GetStatsAsync(stage, ct);
}
