using System.Text.Json;
using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Repositories.Repositories;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Services.WorkTasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace CodeSwitchLabel.Services.Implementations;

/// <summary>
/// TEAM_015 — nghiệp vụ đề xuất câu.
///
/// Phân chia trách nhiệm với database: các bất biến cứng (câu phải validated và chưa có
/// bản ghi âm; mỗi câu một đề xuất chờ; đề xuất chờ giữ câu khỏi hàng đợi ghi âm) do
/// trigger giữ. Service kiểm tra lại để trả thông báo tiếng Việt rõ ràng, nhưng chốt cuối
/// luôn là lược đồ — đường ghi SQL thẳng cũng không lách được.
///
/// Luật của cặp câu (số từ tiếng Anh, quan hệ Anh–Việt, dựng dòng script_word) nằm ở
/// <see cref="ScriptPairRules"/> — dùng chung với luồng duyệt nội dung, không chép lại.
/// </summary>
public class ScriptProposalService(
    CodeSwitchLabelDbContext db,
    IScriptProposalRepository proposals,
    IScriptRepository repository,
    ITaskRepository tasks,
    IReasonRepository reasonRepository,
    IUserDomainRepository domainRepository,
    ITaskProgressTracker taskTracker,
    TimeProvider clock,
    ILogger<ScriptProposalService> logger, CoordinationService? coordination=null) : IScriptProposalService
{
    public async Task<ProposalCreatedDto> CreateAsync(
        string scriptId, long proposerId, CreateProposalRequest request, CancellationToken ct = default)
    {
        if (request.Kind == ProposalKind.Report)
        {
            var result = await CreateUnifiedAsync(new("report", null, null, null, null, request.TaskId,
                scriptId, request.ErrorReasonCode, request.Comment), proposerId, ct);
            return new(result.ProposalId!.Value, scriptId, ProposalKind.Report, ProposalStatus.Pending, result.CreatedAt);
        }

        await using var transaction = await proposals.BeginTransactionAsync(ct);
        var script = await repository.GetForUpdateAsync(scriptId, ct)
                     ?? throw NotFoundException.Script(scriptId);

        if (script.Status != ScriptStatus.Validated)
        {
            throw new ConflictException(
                "script_not_validated",
                $"Cặp câu {scriptId} đang ở trạng thái {script.Status}, chỉ gửi đề xuất được " +
                "cho câu đã duyệt nội dung.");
        }

        var kind = request.Kind!.Value;

        // Sửa nội dung chỉ áp dụng cho câu CHƯA thu: sửa nội dung đã có bản ghi âm sẽ làm
        // transcript của bản ghi cũ không còn khớp với âm thanh. Báo lỗi thì vẫn gửi được:
        // nó không đổi nội dung câu, chỉ nhờ Reviewer kiểm tra.
        if (await repository.HasRecordingsAsync(scriptId, ct))
        {
            throw new ConflictException(
                "script_already_recorded",
                $"Cặp câu {scriptId} đã có bản ghi âm nên không gửi đề xuất sửa được. " +
                "Chỉ báo lỗi mới gửi được cho câu đã thu.");
        }

        if (await proposals.HasPendingAsync(scriptId, ct))
        {
            throw new ConflictException(
                "proposal_pending_exists",
                $"Cặp câu {scriptId} đang có một đề xuất chờ Reviewer xử lý. " +
                "Chờ đề xuất đó xong rồi gửi tiếp.");
        }
        var proposal = new ScriptProposal
        {
            ScriptId = scriptId,
            ProposerId = proposerId,
            Kind = kind,
            Comment = string.IsNullOrWhiteSpace(request.Comment) ? null : request.Comment.Trim(),
            Status = ProposalStatus.Pending,
            CreatedAt = clock.GetUtcNow()
        };

        var (cs, ve) = RequireProposedPair(request);

        // Kiểm bản sửa NGAY lúc gửi, cùng luật với lượt duyệt sửa: giữ nguyên số từ
        // tiếng Anh và quan hệ Anh–Việt. Đề xuất sai luật không được vào hàng chờ.
        var plan = await ScriptPairRules.ValidateEditContentAsync(
            repository, script, cs, ve, request.ProposedAlignment, ct);

        proposal.ProposedCsContent = plan.Cs;
        proposal.ProposedViContent = plan.Vi;

        if (request.ProposedAlignment is { Count: > 0 })
        {
            proposal.ProposedAlignment = JsonSerializer.Serialize(request.ProposedAlignment);
        }

        proposals.Add(proposal);

        try
        {
            await proposals.SaveChangesAsync(ct);
            if (transaction is not null) await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            // Hai đề xuất gửi cùng lúc cho một câu: index một phần uq_script_proposal_pending
            // chặn người thứ hai. Kiểm tra ở trên không bắt được ca đua này.
            throw new ConflictException(
                "proposal_pending_exists",
                $"Cặp câu {scriptId} vừa có người khác gửi đề xuất. Chờ đề xuất đó xong rồi gửi tiếp.");
        }

        return new ProposalCreatedDto(
            proposal.ProposalId, proposal.ScriptId, proposal.Kind, proposal.Status, proposal.CreatedAt);
    }

    /// <summary>Báo lỗi thống nhất cho một câu đã duyệt nội dung (Type = report), dùng cho POST /api/speaker/scripts/submit.</summary>
    public async Task<UnifiedContributionResult> CreateUnifiedAsync(
        ContributeOrReportRequest request, long proposerId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.ScriptId))
            throw new UnprocessableException("script_id_required", "Báo lỗi phải gửi mã câu (scriptId).");

        await using var transaction = await proposals.BeginTransactionAsync(ct);
        var payload=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request)));
        bool replayable=request.TaskId.HasValue && !string.IsNullOrWhiteSpace(request.RequestId);
        if (request.TaskId is long sourceId)
            await tasks.GetForUpdateAsync(sourceId, ct);
        if (replayable)
        {
            var prior=await db.CoordinationEvents.SingleOrDefaultAsync(e=>e.TaskId==request.TaskId &&
                e.Action=="Report" && e.RequestId==request.RequestId,ct);
            if(prior!=null)
            {
                if(prior.ActorId!=proposerId || prior.PayloadHash!=payload)
                    throw new ConflictException("request_id_reused","Mã yêu cầu đã được sử dụng.");
                return JsonSerializer.Deserialize<UnifiedContributionResult>(prior.Result)!;
            }
        }
        var script = await repository.GetForUpdateAsync(request.ScriptId, ct)
                     ?? throw NotFoundException.Script(request.ScriptId);

        if (script.Status != ScriptStatus.Validated)
        {
            throw new ConflictException(
                "script_not_validated",
                $"Cặp câu {request.ScriptId} đang ở trạng thái {script.Status}, chỉ báo lỗi được cho câu đã duyệt nội dung.");
        }

        if (string.IsNullOrWhiteSpace(request.ErrorReasonCode))
        {
            throw new UnprocessableException(
                "error_reason_required", "Báo lỗi phải chọn lý do lỗi (errorReasonCode).");
        }

        var reportTaskScript = await FindReportTaskScriptAsync(request.ScriptId, request.TaskId, proposerId, ct);
        if (request.TaskScriptId.HasValue && request.TaskScriptId != reportTaskScript?.TaskScriptId)
            throw new ConflictException("task_item_mismatch", "Sai lượt giao câu.");
        var rootIdForReport = reportTaskScript is null ? (long?)null :
            reportTaskScript.Task.ParentTaskId ?? reportTaskScript.TaskId;
        var pending = await db.ScriptProposals.Include(p => p.Reports)
            .SingleOrDefaultAsync(p => p.ScriptId == request.ScriptId && p.Status == ProposalStatus.Pending, ct);
        if (pending != null && (pending.Kind != ProposalKind.Report || rootIdForReport == null ||
            !pending.Reports.Any(r => r.RootTaskId == rootIdForReport)))
            throw new ConflictException("proposal_pending_exists", "Câu đang có đề xuất khác chờ xử lý.");

        var replacements = await repository.GetReportReplacementCandidatesAsync(
            script.ScriptId, proposerId, script.Domain, 4, ct);
        var reason = await reasonRepository.ResolveActiveReasonIdAsync(
            request.ErrorReasonCode, "Báo lỗi một cặp câu thì bắt buộc chọn lý do.", ct);
        var comment = string.IsNullOrWhiteSpace(request.Comment) ? null : request.Comment.Trim();
        var now = clock.GetUtcNow();
        var proposal = pending ?? new ScriptProposal
        {
            ScriptId = request.ScriptId, ProposerId = proposerId, Kind = ProposalKind.Report,
            Comment = comment, Status = ProposalStatus.Pending, CreatedAt = now,
            ErrorReasonId = reason, ReportTaskScriptId = reportTaskScript?.TaskScriptId
        };
        if (pending == null) proposals.Add(proposal);
        if (reportTaskScript != null)
        {
            proposal.Reports.Add(new ScriptReportOccurrence
            {
                TaskScriptId = reportTaskScript.TaskScriptId, RootTaskId = rootIdForReport!.Value,
                SpeakerId = proposerId, ErrorReasonId = reason, Comment = comment, CreatedAt = now
            });
            reportTaskScript.Status = TaskScriptStatus.Reported;
        }

        try
        {
            await proposals.SaveChangesAsync(ct);
            long? replacement=null;
            int? remaining=null, missing=null;
            if (reportTaskScript is not null)
            {
                if(coordination!=null)
                {
                    replacement=await coordination.Replace(reportTaskScript,ct);
                    var owner=await tasks.GetForUpdateAsync(reportTaskScript.TaskId,ct);
                    if (owner?.ParentTaskId is long parentId)
                        await coordination.EnsureReportReview(await db.WorkTasks.SingleAsync(t => t.TaskId == parentId, ct), ct);
                    if(owner?.CoordinationStage!=null || owner?.ParentTaskId!=null)
                    {
                        var rootId=owner.ParentTaskId??owner.TaskId;
                        remaining=await db.TaskScripts.CountAsync(i=>i.TaskId==rootId && i.Status==TaskScriptStatus.Buffer,ct);
                        missing=await db.TaskScripts.CountAsync(i=>(i.TaskId==rootId || i.Task.ParentTaskId==rootId) &&
                            i.Status==TaskScriptStatus.Reported && !db.TaskScripts.Any(x=>x.RootTaskScriptId==(i.RootTaskScriptId??i.TaskScriptId)
                                && x.TaskScriptId>i.TaskScriptId),ct);
                    }
                }
                await taskTracker.RefreshStatusAsync(reportTaskScript.TaskId, ct);
            }
            var result=new UnifiedContributionResult(proposal.ScriptId,"report",proposal.Status.ToString(),proposal.CreatedAt,
                remaining==null ? [.. replacements.Select(ScriptMapper.ToListItem)] : [],replacement,remaining,missing,proposal.ProposalId,pending != null);
            if(replayable)
            {
                db.CoordinationEvents.Add(new CoordinationEvent {TaskId=request.TaskId!.Value,ActorId=proposerId,Action="Report",
                    RequestId=request.RequestId!,PayloadHash=payload,Result=JsonSerializer.Serialize(result),CreatedAt=clock.GetUtcNow()});
                await db.SaveChangesAsync(ct);
            }
            if(transaction!=null) await transaction.CommitAsync(ct);
            return result;
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            throw new ConflictException(
                "proposal_pending_exists",
                $"Cặp câu {request.ScriptId} vừa có người khác gửi đề xuất. Chờ đề xuất đó xong rồi gửi tiếp.");
        }


    }

    private async Task<TaskScript?> FindReportTaskScriptAsync(
        string scriptId, long? taskId, long speakerId, CancellationToken ct)
    {
        var query = db.TaskScripts.Include(ts => ts.Task)
            .Where(ts => ts.ScriptId == scriptId &&
                         (ts.Status == TaskScriptStatus.Pending ||
                          ts.Status == TaskScriptStatus.Skipped ||
                          ts.Status == TaskScriptStatus.Completed))
            .Where(ts => ts.Task.TaskType == TaskType.Recording &&
                         ts.Task.Status != WorkTaskStatus.Cancelled)
            .Where(ts => ts.AssigneeUserId == speakerId)
            .Where(ts => ts.Task.Assignments.Any(a =>
                a.UserId == speakerId &&
                (a.AssignmentStatus == AssignmentStatus.Active ||
                 a.AssignmentStatus == AssignmentStatus.Completed)));

        if (taskId.HasValue) query = query.Where(ts => ts.TaskId == taskId.Value);

        var item = await query.OrderBy(ts => ts.TaskId).ThenBy(ts => ts.TaskScriptId)
            .FirstOrDefaultAsync(ct);
        if (item != null && await tasks.IsHardLockedAsync(item.TaskId, clock.GetUtcNow(), ct))
            throw new ConflictException("task_deadline_passed", "Ngoài thời gian ghi âm và báo lỗi.");
        if (taskId.HasValue && item is null)
        {
            throw new ConflictException(
                "report_task_item_not_found",
                "Cặp câu không thuộc gói thu âm của bạn trong task được chỉ định hoặc không thể báo lỗi lúc này.");
        }

        return item;
    }

    public async Task<PagedResult<ProposalQueueItemDto>> ListAsync(
        ProposalQueueQuery query, CancellationToken ct = default, long? reviewerId = null)
    {
        var (items, total) = await proposals.ListPendingAsync(
            query.Kind, query.Domain, query.Keyword, query.Page, query.PageSize,
            query.ToSort<ProposalSortField>(), query.TaskId, query.FreePoolOnly, ct, reviewerId, query.ReviewTaskId);

        return new PagedResult<ProposalQueueItemDto>(
            [.. items.Select(ToQueueItem)], query.Page, query.PageSize, total);
    }

    public async Task<PagedResult<SpeakerProposalHistoryDto>> ListForProposerAsync(
        long proposerId, SpeakerProposalHistoryQuery query, CancellationToken ct = default)
    {
        var (items, total) = await proposals.ListByProposerAsync(
            proposerId, query.Kind, query.Status, query.Page, query.PageSize,
            query.ToSort<ProposalSortField>(), ct);

        return new PagedResult<SpeakerProposalHistoryDto>(
            [.. items.Select(p => ToHistoryItem(p, proposerId))], query.Page, query.PageSize, total);
    }

    public async Task<ProposalDraftDto> SaveDraftAsync(
        long proposalId, long reviewerId, SaveProposalDraftRequest request, CancellationToken ct = default)
    {
        await using var transaction = await proposals.BeginTransactionAsync(ct);
        var reviewTask = request.ReviewTaskId is long id ? await tasks.GetForUpdateAsync(id, ct) : null;
        var proposal = await proposals.LockAsync(proposalId, ct)
                       ?? throw new NotFoundException(
                           "proposal_not_found", $"Không tìm thấy đề xuất #{proposalId}.");

        if (proposal.Status != ProposalStatus.Pending)
        {
            throw new ConflictException(
                "proposal_already_decided",
                $"Đề xuất #{proposalId} đã được xử lý ({proposal.Status}) nên không lưu nháp được nữa.");
        }

        await CheckReportOwner(proposal, reviewerId, reviewTask, ct);
        if (string.IsNullOrWhiteSpace(request.CsContent) || string.IsNullOrWhiteSpace(request.ViContent))
        {
            throw new UnprocessableException(
                "draft_pair_required",
                "Bản nháp phải có cả câu chen tiếng Anh lẫn câu thuần Việt — sửa là sửa cả cặp.");
        }

        var cs = request.CsContent.Trim();
        var ve = request.ViContent.Trim();
        var alignment = request.Alignment is { Count: > 0 } ? request.Alignment : null;

        // Cùng luật với lượt duyệt sửa; Report được phép trên câu đã thu nên bỏ qua
        // chốt "đã có bản ghi âm" — chốt đó chỉ dành cho đề xuất Sửa.
        var plan = await ScriptPairRules.ValidateEditContentAsync(
            repository, proposal.Script, cs, ve, alignment, ct,
            allowRecorded: proposal.Kind == ProposalKind.Report);

        var now = clock.GetUtcNow();

        proposal.DraftCsContent = plan.Cs;
        proposal.DraftViContent = plan.Vi;
        proposal.DraftAlignment = alignment is null ? null : JsonSerializer.Serialize(alignment);
        proposal.DraftSavedBy = reviewerId;
        proposal.DraftSavedAt = now;

        await proposals.SaveChangesAsync(ct);

        if (transaction != null) await transaction.CommitAsync(ct);
        var effective = alignment
                        ?? DeserializeAlignment(proposal.DraftAlignment)
                        ?? DeserializeAlignment(proposal.ProposedAlignment)
                        ?? [.. ScriptPairRules.ToAlignment(proposal.Script.Words)];

        return new ProposalDraftDto(proposalId, proposal.ScriptId, plan.Cs, plan.Vi, effective, reviewerId, now);
    }

    public async Task<ProposalResolutionDto> ResolveAsync(
        long proposalId, long reviewerId, ResolveProposalRequest request, CancellationToken ct = default)
    {
        var decision = request.Decision!.Value;
        var now = clock.GetUtcNow();

        await using var transaction = await proposals.BeginTransactionAsync(ct);

        var lockedReview = request.ReviewTaskId is long id ? await tasks.GetForUpdateAsync(id, ct) : null;
        // Khoá dòng đề xuất: hai Reviewer bấm cùng lúc thì người thứ hai xếp hàng chờ, đọc
        // thấy quyết định của người thứ nhất rồi mới kiểm tra trạng thái — không ghi đè nhau.
        var proposal = await proposals.LockAsync(proposalId, ct)
                       ?? throw new NotFoundException(
                           "proposal_not_found", $"Không tìm thấy đề xuất #{proposalId}.");

        if (proposal.Status != ProposalStatus.Pending)
        {
            throw new ConflictException(
                "proposal_already_decided",
                $"Đề xuất #{proposalId} đã được xử lý ({proposal.Status}) nên không đổi quyết định được nữa.");
        }

        if (proposal.Kind == ProposalKind.Report)
        {
            if (!request.ReviewTaskId.HasValue)
                throw new UnprocessableException(
                    "review_task_required", "Xử lý báo lỗi phải chỉ định task Review được giao cho bạn.");

            var assignedTaskId = request.ReviewTaskId.Value;
            await CheckReportOwner(proposal, reviewerId, lockedReview, ct);
            var reviewTask = lockedReview;
            var assigned = reviewTask is not null &&
                reviewTask.TaskType == TaskType.Review &&
                reviewTask.Status != WorkTaskStatus.Cancelled &&
                await db.TaskAssignments.AnyAsync(a =>
                    a.TaskId == assignedTaskId &&
                    a.UserId == reviewerId &&
                    (a.AssignmentStatus == AssignmentStatus.Active ||
                     a.AssignmentStatus == AssignmentStatus.Completed), ct);
            if (!assigned)
                throw new ForbiddenException(
                    "report_review_task_not_assigned",
                    $"Task Review #{assignedTaskId} không được giao cho bạn hoặc đã bị huỷ.");

            if (reviewTask!.EnforceDeadline && reviewTask.Deadline < now)
                throw new ConflictException("task_deadline_passed", "Nhiệm vụ duyệt đã quá hạn.");
            if (proposal.ReportTaskScriptId is long itemId)
            {
                var blocked = ReviewRepository.BlockedRecordingTasks(db, now);
                if (await db.TaskScripts.AnyAsync(x => x.TaskScriptId == itemId && blocked.Contains(x.TaskId), ct))
                    throw new ConflictException("review_stage_closed", "Ngoài thời gian duyệt báo lỗi.");
            }
        }

        var script = proposal.Script;
        ScriptReview? review = null;
        long? scriptReviewId = null;
        TaskScript? reportedItem = null;
        List<long>? affectedTaskIds = null;

        if (decision == ProposalDecision.Rejected)
        {
            proposal.DecisionNote = RequireDecisionNote(request);
            proposal.Status = ProposalStatus.Rejected;

            // Reviewer kết luận câu không lỗi: trả mục về pending để Speaker thu tiếp
            // thay vì để câu treo reported vĩnh viễn trong gói. Report trên cặp đã
            // duyệt đạt thì mục về lại completed — không bắt thu lại bản đang đúng.
            if (proposal.Kind == ProposalKind.Report && proposal.ReportTaskScriptId is { } reportItemId)
            {
                reportedItem = await db.TaskScripts.FirstOrDefaultAsync(
                    ts => ts.TaskScriptId == reportItemId && ts.Task.CoordinationStage==null && ts.Task.ParentTaskId==null, ct);
                if (reportedItem is not null)
                {
                    reportedItem.Status =
                        reportedItem.AssigneeUserId is { } assignee &&
                        await tasks.IsScriptFullyApprovedForSpeakerAsync(
                            script.ScriptId, assignee, ct)
                            ? TaskScriptStatus.Completed
                            : TaskScriptStatus.Pending;
                }
            }
        }
        else if (decision == ProposalDecision.Deleted)
        {
            // Loại hẳn câu khỏi kho: soft-delete, không xoá dòng nào. Trigger
            // fn_script_queue_sync rút câu khỏi mọi chặng; đề xuất vẫn còn trong lịch sử.
            proposal.DecisionNote = string.IsNullOrWhiteSpace(request.Comment) ? null : request.Comment.Trim();
            proposal.Status = ProposalStatus.Deleted;

            script.Status = ScriptStatus.Deactivated;
            script.UpdatedAt = now;
        }
        else
        {
            // Duyệt = chốt nội dung mới cho câu, nên người duyệt phải đúng chủ đề — cùng
            // luật với duyệt nội dung (trigger trg_script_validated_domain là chốt cuối).
            await domainRepository.EnsureDomainQualifiedAsync(reviewerId, script.Domain, ct);

            var (cs, ve, alignment) = RequireAppliedContent(request, proposal);

            // Cùng luật với lượt duyệt sửa. Ca hiếm: có bản ghi âm xuất hiện trong lúc đề
            // xuất chờ thì duyệt SỬA phải dừng; Report thì được — nội dung mới thay bản cũ
            // và các bản ghi cũ bị loại ngay dưới đây (từ chối thì vẫn xử lý được, xem trên).
            var plan = await ScriptPairRules.ValidateEditContentAsync(
                repository, script, cs, ve, alignment, ct,
                allowRecorded: proposal.Kind == ProposalKind.Report);

            if (proposal.Kind == ProposalKind.Report && plan.Cs == script.CsContent && plan.Vi == script.ViContent &&
                (plan.Words is null || plan.Words.Select(w => (w.EnWord, w.ViWord)).SequenceEqual(
                    script.Words.OrderBy(w => w.WordPosition).Select(w => (w.EnWord, w.ViWord)))))
                throw new UnprocessableException("report_unchanged", "Sửa câu trước khi lưu hoặc từ chối báo lỗi.");

            // Lượt duyệt sửa ghi vào lịch sử câu: nội dung đổi lần hai nhờ đề xuất, người
            // chốt là Reviewer. Đây cũng là dấu vết cho màn hình lịch sử duyệt.
            review = new ScriptReview
            {
                ScriptId = script.ScriptId,
                UserId = reviewerId,
                Action = ScriptReviewAction.Edited,
                EditedCsContent = plan.Cs,
                EditedViContent = plan.Vi,
                Comment = string.IsNullOrWhiteSpace(request.Comment) ? null : request.Comment.Trim(),
                ReviewedAt = now
            };

            repository.AddReview(review);
            ScriptPairRules.ApplyEdit(repository, script, plan);

            // Report trên câu đã thu: nội dung đổi thì bản ghi cũ lệch transcript.
            // Loại chúng, bỏ khỏi hàng chờ duyệt và trả mục câu về Pending để thu lại.
            if (proposal.Kind == ProposalKind.Report &&
                await repository.HasRecordingsAsync(script.ScriptId, ct))
            {
                affectedTaskIds = await db.TaskScripts
                    .Where(ts => ts.ScriptId == script.ScriptId)
                    .Select(ts => ts.TaskId)
                    .Concat(db.Recordings
                        .Where(r => r.ScriptId == script.ScriptId && r.TaskId != null)
                        .Select(r => r.TaskId!.Value))
                    .Concat(db.TaskRecordings
                        .Where(tr => tr.Recording.ScriptId == script.ScriptId)
                        .Select(tr => tr.TaskId))
                    .Distinct()
                    .ToListAsync(ct);

                await db.Recordings
                    .Where(r => r.ScriptId == script.ScriptId &&
                                r.Status != RecordingStatus.Rejected)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(r => r.Status, RecordingStatus.Rejected)
                        .SetProperty(r => r.DiscardedAt, now)
                        .SetProperty(r => r.DiscardedBy, reviewerId), ct);

                await db.TaskRecordings
                    .Where(tr => tr.Recording.ScriptId == script.ScriptId &&
                                 tr.Status == TaskRecordingStatus.Queued)
                    .ExecuteUpdateAsync(
                        s => s.SetProperty(tr => tr.Status, TaskRecordingStatus.Skipped), ct);

                await db.TaskScripts
                    .Where(ts => ts.ScriptId == script.ScriptId &&
                                 (ts.Status == TaskScriptStatus.Completed ||
                                  (ts.Status == TaskScriptStatus.Reported && ts.Task.CoordinationStage==null && ts.Task.ParentTaskId==null)))
                    .ExecuteUpdateAsync(
                        s => s.SetProperty(ts => ts.Status, TaskScriptStatus.Pending), ct);
            }

            else if (proposal.Kind == ProposalKind.Report && proposal.ReportTaskScriptId is { } correctedId)
            {
                // A speaker can report incorrect text before uploading either variant.
                reportedItem = await db.TaskScripts.SingleOrDefaultAsync(
                    x => x.Task.CoordinationStage==null && x.Task.ParentTaskId==null && x.TaskScriptId == correctedId && x.Status == TaskScriptStatus.Reported, ct);
                if (reportedItem is not null) reportedItem.Status = TaskScriptStatus.Pending;
            }

            // Bản đã chốt cũng là bản nháp cuối cùng — giữ lại để lần sau tra được
            // Reviewer đã dựa trên nội dung nào.
            proposal.DraftCsContent = plan.Cs;
            proposal.DraftViContent = plan.Vi;
            proposal.DraftAlignment = alignment is null ? null : JsonSerializer.Serialize(alignment);
            proposal.DraftSavedBy = reviewerId;
            proposal.DraftSavedAt = now;

            proposal.DecisionNote = string.IsNullOrWhiteSpace(request.Comment) ? null : request.Comment.Trim();
            proposal.Status = ProposalStatus.Accepted;
        }

        // Kết quả và mốc quyết định phải nằm trong CÙNG một lần lưu: ràng buộc
        // ck_script_proposal_decision của lược đồ buộc status rời 'pending' đi đôi
        // với decided_at, không cho ghi lệch nhịp.
        // Bind the free-pool report only after validation succeeds.
        if (proposal.Kind == ProposalKind.Report) proposal.ReviewTaskId = request.ReviewTaskId;
        proposal.DecidedBy = reviewerId;
        proposal.DecidedAt = now;

        // Trigger fn_script_proposal_close_on_script chạy khi câu bị loại; đề xuất đã chốt
        // không cần trả câu về đâu nữa vì gói câu nằm ở task_script, không có hàng đợi ghi âm.
        // Mã lượt duyệt sửa có sau lần lưu này; đọc trước khi commit để còn dùng cho response.
        await proposals.SaveChangesAsync(ct);
        scriptReviewId = review?.ScriptReviewId;

        if (affectedTaskIds is not null)
        {
            foreach (var taskId in affectedTaskIds)
                await taskTracker.RefreshStatusAsync(taskId, ct);
        }

        if (reportedItem is not null)
            await taskTracker.RefreshStatusAsync(reportedItem.TaskId, ct);

        // deactivate câu phải đóng luôn mục task_script/task_recording của nó —
        // cùng việc ScriptService.DeactivateAsync làm, nếu không task không bao giờ đạt.
        if (decision == ProposalDecision.Deleted)
        {
            await taskTracker.OnPairDiscardedAsync(script.ScriptId, ct);
        }

        if (proposal.ReviewTaskId is { } reviewTaskId)
            await taskTracker.RefreshStatusAsync(reviewTaskId, ct);

        if (transaction is not null) await transaction.CommitAsync(ct);

        logger.LogInformation(
            "TEAM_015: reviewer {ReviewerId} xử lý đề xuất #{ProposalId} của câu {ScriptId}: {Decision}",
            reviewerId, proposalId, proposal.ScriptId, decision);

        return new ProposalResolutionDto(
            proposal.ProposalId, proposal.ScriptId, proposal.Kind, proposal.Status, script.Status,
            proposal.DecidedBy, proposal.DecidedAt, proposal.DecisionNote, scriptReviewId);
    }

    private async Task CheckReportOwner(ScriptProposal proposal, long reviewerId, WorkTask? task, CancellationToken ct)
    {
        if (proposal.Kind != ProposalKind.Report) return;
        if (proposal.ReviewTaskId == null && task?.ReportRootTaskId == null &&
            !await db.TaskScripts.AnyAsync(s => s.TaskScriptId == proposal.ReportTaskScriptId &&
                (s.Task.CoordinationStage != null || s.Task.ParentTaskId != null), ct)) return;
        if (task?.ReportRootTaskId == null || task.TaskId != proposal.ReviewTaskId ||
            proposal.AssignedReviewerId != reviewerId || task.Status != WorkTaskStatus.InProgress ||
            !await db.TaskAssignments.AnyAsync(a => a.TaskId == task.TaskId && a.UserId == reviewerId &&
                a.AssignmentStatus == AssignmentStatus.Active, ct))
            throw new ForbiddenException("report_not_assigned", "Bạn không được giao duyệt câu này.");
        if (task.Deadline <= clock.GetUtcNow())
            throw new ConflictException("task_deadline_passed", "Đã hết hạn duyệt báo lỗi.");
    }

    // ----------------------------------------------------------------- nội bộ


    private static (string Cs, string Ve) RequireProposedPair(CreateProposalRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.ProposedCsContent) ||
            string.IsNullOrWhiteSpace(request.ProposedViContent))
        {
            throw new UnprocessableException(
                "proposed_pair_required",
                "Đề xuất sửa thì phải gửi cả câu chen tiếng Anh lẫn câu thuần Việt đã sửa — " +
                "lược đồ chỉ chấp nhận sửa theo cặp.");
        }

        return (request.ProposedCsContent.Trim(), request.ProposedViContent.Trim());
    }

    private static string RequireDecisionNote(ResolveProposalRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Comment))
        {
            throw new UnprocessableException(
                "decision_note_required",
                "Từ chối đề xuất thì bắt buộc ghi lý do để Speaker biết vì sao.");
        }

        return request.Comment.Trim();
    }

    /// <summary>
    /// Bản chốt lưu vào câu khi duyệt, theo thứ tự: `applied*` của request (client cũ vẫn
    /// chạy), bản nháp Reviewer đã lưu, rồi bản sửa của đề xuất Edit. Đề xuất Report không
    /// có bản sẵn nên Reviewer bắt buộc phải lưu nháp hoặc gửi kèm.
    /// </summary>
    private static (string Cs, string Ve, List<AlignmentItem>? Alignment) RequireAppliedContent(
        ResolveProposalRequest request, ScriptProposal proposal)
    {
        var cs = request.AppliedCsContent ?? proposal.DraftCsContent ?? proposal.ProposedCsContent;
        var ve = request.AppliedViContent ?? proposal.DraftViContent ?? proposal.ProposedViContent;

        if (string.IsNullOrWhiteSpace(cs) || string.IsNullOrWhiteSpace(ve))
        {
            throw new UnprocessableException(
                "applied_content_required",
                "Duyệt đề xuất là chốt nội dung mới cho cặp câu, nên phải gửi cả hai câu đã chốt.");
        }

        var alignment = request.AppliedAlignment is { Count: > 0 }
            ? request.AppliedAlignment
            : DeserializeAlignment(proposal.DraftAlignment)
              ?? DeserializeAlignment(proposal.ProposedAlignment);

        return (cs.Trim(), ve.Trim(), alignment);
    }

    private static List<AlignmentItem>? DeserializeAlignment(string? json) =>
        string.IsNullOrWhiteSpace(json)
            ? null
            : JsonSerializer.Deserialize<List<AlignmentItem>>(json);

    private static ProposalQueueItemDto ToQueueItem(ScriptProposal p)
    {
        var script = p.Script;

        // Bản đề xuất không kèm lời giải thì Reviewer thấy lời giải hiện có của câu —
        // đúng bản sẽ được giữ nếu duyệt.
        var proposedAlignment = DeserializeAlignment(p.ProposedAlignment)
                                ?? [.. ScriptPairRules.ToAlignment(script.Words)];

        return new ProposalQueueItemDto(
            p.ProposalId, p.Kind, p.Status, p.ScriptId, script.Domain,
            p.ProposerId, p.Proposer.FullName,
            p.ErrorReason?.ReasonCode, p.ErrorReason?.Description,
            p.Comment, p.CreatedAt,
            ToSentence(script.CsContent, script.ViContent, ScriptPairRules.ToAlignment(script.Words)),
            p.ProposedCsContent is null || p.ProposedViContent is null
                ? null
                : ToSentence(p.ProposedCsContent, p.ProposedViContent, proposedAlignment),
            p.DraftCsContent is null || p.DraftViContent is null
                ? null
                : ToSentence(
                    p.DraftCsContent, p.DraftViContent,
                    DeserializeAlignment(p.DraftAlignment) ?? proposedAlignment),
            p.ReviewTaskId, p.Reports.OrderBy(r => r.CreatedAt).Select(r =>
                new ReportDetail(r.SpeakerId, r.ErrorReason.ReasonCode, r.Comment, r.CreatedAt)).ToList());
    }

    private static SpeakerProposalHistoryDto ToHistoryItem(ScriptProposal p, long speakerId)
    {
        var own = p.Reports.Where(r => r.SpeakerId == speakerId).MaxBy(r => r.CreatedAt);
        var reason = own?.ErrorReason ?? p.ErrorReason;
        var script = p.Script;
        var proposedAlignment = DeserializeAlignment(p.ProposedAlignment)
                                ?? [.. ScriptPairRules.ToAlignment(script.Words)];

        return new SpeakerProposalHistoryDto(
            p.ProposalId, p.Kind, p.Status, p.ScriptId, script.Domain,
            reason?.ReasonCode, reason?.Description,
            own == null ? p.Comment : own.Comment, own?.CreatedAt ?? p.CreatedAt,
            ToSentence(script.CsContent, script.ViContent, ScriptPairRules.ToAlignment(script.Words)),
            p.ProposedCsContent is null || p.ProposedViContent is null
                ? null
                : ToSentence(p.ProposedCsContent, p.ProposedViContent, proposedAlignment),
            p.DecidedBy, p.DecidedByUser?.FullName, p.DecidedAt, p.DecisionNote);
    }

    private static ProposalSentenceDto ToSentence(
        string cs, string ve, IReadOnlyList<AlignmentItem> alignment) =>
        new(cs, ScriptPairRules.SafeStrip(cs), ve, ScriptPairRules.SafeStrip(ve), alignment);

    // Chỉ mục duy nhất ngăn hai yêu cầu đồng thời tạo hai đề xuất chờ cho cùng một câu.
    private static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is Npgsql.PostgresException pg &&
        pg.SqlState == Npgsql.PostgresErrorCodes.UniqueViolation;
}
