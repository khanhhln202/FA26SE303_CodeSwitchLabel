using CodeSwitchLabel.Api.Infrastructure;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Repositories.Repositories;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Services.WorkTasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchLabel.Api.Controllers;

/// <summary>
/// Task Manager tạo task, chọn mục, giao cho người làm và theo dõi tiến độ.
/// </summary>
/// <remarks>
/// Bốn loại task:
///
/// - **Recording** — danh sách cặp câu (script) giao cho một hoặc nhiều Speaker thu âm. Đếm theo cặp: đủ cả hai bản CS + VI đạt mới tính.
/// - **Contribution** — task nhận câu do tình nguyện viên đóng góp. Không chọn mục thủ công; Speaker hoặc Reviewer có thể nhận task.
/// - **Review** — danh sách bản ghi chờ duyệt giao cho một hoặc nhiều Reviewer. Đếm theo bản ghi. Mỗi bản ghi
///   được duyệt mù và có thể chốt sớm khi đủ đa số. Mục công việc gắn với bản ghi, không gắn với số vòng.
///   Task duyệt cũng là nơi chia lô câu văn bản cho từng Reviewer duyệt nội dung (`text_review.batch_size`).
/// - **Video** — task xử lý video nguồn ở các bước transcript và nhãn. Có thể truyền `videoIds`; nếu không truyền thì
///   dùng `targetQty` để tạo task theo quy mô chỉ tiêu.
///
/// Trạng thái **tự chạy theo công việc thật**: đạt chỉ tiêu thì Completed, chưa đạt thì
/// InProgress, đã huỷ thì giữ nguyên.
///
/// còn đúng ba trạng thái — `InProgress`, `Completed`, `Cancelled`. Trước đây có
/// thêm `Draft` và `Open`, nhưng hai trạng thái đó chỉ nói về việc giao chứ không nói về việc
/// làm. Task Manager vẫn đổi trạng thái bằng tay được qua `PATCH /api/tasks/{id}`; hệ thống
/// không ghi đè ngay, chỉ tính lại khi chỉ tiêu hoặc việc nộp/duyệt thật sự thay đổi.
/// </remarks>
[ApiController]
[Route("api/tasks")]
[Tags(ApiTags.Tasks)]
[Authorize(Roles = "TaskManager,Admin")]
public class TasksController(ITaskService taskService, CodeSwitchLabelDbContext db) : ControllerBase
{
    /// <summary>Xem giai đoạn thu âm của nhiệm vụ.</summary>
    /// <remarks>
    /// Chọn task Recording trong GET /api/tasks. Đọc các mốc trước khi điều chỉnh lịch.
    ///
    /// Dùng các mốc của chính nhiệm vụ để xác định giai đoạn còn mở. Giữ lại lịch vừa đọc khi chuẩn bị gia
    /// hạn để đối chiếu thay đổi.
    /// </remarks>
    [HttpGet("{id:long}/recording-schedule")]
    [Tags(ApiTags.Coordination)]
    public Task<RecordingStage> Schedule(long id, CancellationToken ct) =>
        taskService.ScheduleAsync(id, null, User.GetUserId(), User.IsInRole("Admin"), ct);

    /// <summary>Cập nhật lịch thu âm của nhiệm vụ.</summary>
    /// <remarks>
    /// Đọc lịch hiện tại bằng GET cùng đường dẫn. Gửi các hạn ghi, duyệt, ghi bù, duyệt bù và dự phòng (reserveUntil), kèm múi giờ. Bỏ mốc dự phòng để giữ lịch cũ cho nhiệm vụ chưa điều phối.
    ///
    /// Kiểm tra thứ tự các mốc từ thu âm đến duyệt cuối. Khi thay đổi một hạn ở giữa, đối chiếu cả hai mốc
    /// liền kề rồi đọc lại lịch đã lưu.
    /// </remarks>
    [HttpPut("{id:long}/recording-schedule")]
    [Tags(ApiTags.Coordination)]
    public Task<RecordingStage> SetSchedule(long id, [FromBody] RecordingSchedule schedule, CancellationToken ct) =>
        taskService.ScheduleAsync(id, schedule, User.GetUserId(), User.IsInRole("Admin"), ct);

    /// <summary>Lấy số Reviewer tối thiểu cho task duyệt bản ghi.</summary>
    /// <remarks>
    /// Trả một số nguyên theo cấu hình hiện hành để Task Manager hoặc Admin kiểm tra trước khi phân công.
    ///
    /// Dùng giá trị trả về để kiểm tra số người duyệt trước khi tạo phân công ghi âm kết hợp duyệt. Đọc lại
    /// khi thay đổi cấu hình thay vì cố định con số trong giao diện.
    /// </remarks>
    [SharedRead]
    [HttpGet("recording-review/minimum-reviewers")]
    [Authorize(Roles = "TaskManager,Admin")]
    public async Task<ActionResult<int>> MinimumRecordingReviewers(CancellationToken ct) =>
        Ok(await taskService.GetMinimumRecordingReviewersAsync(ct));

    /// <summary>Tạo task mới — ở trạng thái InProgress. `waveId` để trống tạo task độc lập.</summary>
    /// <remarks>
    /// **Các trường bắt buộc:** `taskType` và `deadline`. `targetQty` bắt buộc với mọi task trừ `Video`
    /// có thể thay bằng danh sách `videoIds`.
    ///
    /// - **Recording:** gửi `targetQty`; có thể thêm `domain`, `batchId` hoặc `scriptIds`,
    ///   `assigneeUserIds` và `managerId`. `batchId` hoặc `scriptIds` dùng để chọn câu,
    ///   không gửi cả hai thì hệ thống tự tìm câu theo chủ đề. Nếu tạo task kèm assignee,
    ///   assignee phải là Speaker và task phải có đủ câu cho chỉ tiêu.
    /// - **Contribution:** gửi `targetQty`, có thể thêm `domain`, `assigneeUserIds` và `managerId`.
    ///   Task không nhận mục thủ công bằng `scriptIds`, `batchId` hoặc `videoIds`.
    /// - **Review:** gửi `targetQty`, có thể thêm `domain`, `assigneeUserIds` và `managerId`.
    ///   Assignee phải là Reviewer. Không gửi assignee thì task được tạo trống, có thể giao sau.
    /// - **Video:** gửi `targetQty` để tự chọn video đang sẵn sàng, hoặc dùng `videoIds` để ưu tiên
    ///   các video cụ thể và `excludedVideoIds` để loại video khỏi phần tự chọn. Backend tự lấp
    ///   các vị trí còn thiếu bằng video sẵn sàng mới nhất. Task Video cần ít nhất 1 và tối đa 1000 video;
    ///   vượt quá giới hạn backend trả `422 video_task_size_invalid`; thiếu video sẵn sàng trả
    ///   `422 video_task_insufficient_videos`. Nếu bỏ `targetQty`, chỉ các `videoIds` được chọn
    ///   mới được thêm và chỉ tiêu bằng số đó. Video được chọn phải chưa thuộc task khác.
    ///
    /// `waveId` là tùy chọn. Task gắn chiến dịch phải thuộc cùng chủ đề. Hạn có thể gửi kèm múi giờ,
    /// ví dụ `2026-09-30T17:00:00+07:00`; backend lưu UTC. `startDate` và `deadline` bắt buộc;
    /// `enforceDeadline` và `description` là tùy chọn.
    ///
    /// Không gửi `assigneeUserIds` thì task được tạo rỗng và có thể giao người sau.
    /// Phản hồi mặc định có kèm danh sách `items`; thêm `?includeItems=false` để giảm tải khi task có nhiều câu.
    ///
    /// Xác định nguồn dữ liệu và loại nhiệm vụ trước khi đặt chỉ tiêu. Nếu tạo đợt từ tên nhiệm vụ, chỉ dùng
    /// với Contribution, có tên và chủ đề, đồng thời để trống `waveId`.
    /// </remarks>
    [HttpPost]
    [Authorize(Roles = "TaskManager,Admin")]
    [ProducesResponseType(typeof(TaskDetailDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<TaskDetailDto>> Create(
        [FromBody] CreateTaskRequest request, [FromQuery] bool includeItems = true, CancellationToken ct = default)
    {
        var created = await taskService.CreateAsync(request, User.GetUserId(), User.IsInRole("Admin"), ct, includeItems);
        return CreatedAtAction(nameof(Get), new { id = created.Summary.TaskId }, created);
    }

    /// <summary>Tạo task Recording và Review cùng lúc trong một chiến dịch.</summary>
    /// <remarks>
    /// Gửi hai đối tượng <c>recording</c> và <c>review</c> (mỗi đối tượng dùng schema của POST /api/tasks).
    /// Hai task có cùng <c>waveId</c> hoặc cùng để null, lần lượt có loại Recording và Review.
    /// Khi chọn câu cụ thể từ một wave mà không chỉ định nguồn kho khác, task Recording chỉ lấy câu từ wave đó.
    /// Task Review được liên kết riêng với task Recording; khi Speaker nộp bản ghi đạt QC,
    /// backend chỉ đưa bản ghi vào hàng chờ Review ghép với task Recording đó.
    /// Hai task được tạo trong một transaction và trả về cùng response.
    /// Mặc định phản hồi có kèm danh sách `items`; thêm `?includeItems=false` để nhận phản hồi gọn hơn.
    ///
    /// Giữ riêng ID của phần ghi và phần duyệt sau khi tạo. Dùng nhiệm vụ ghi cho gói của Speaker và nhiệm vụ
    /// duyệt cho phân công của Reviewer.
    /// </remarks>
    [HttpPost("recording-review")]
    [Authorize(Roles = "TaskManager,Admin")]
    [ProducesResponseType(typeof(RecordingReviewTasksDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<RecordingReviewTasksDto>> CreateRecordingReview(
        [FromBody] CreateRecordingReviewTasksRequest request, [FromQuery] bool includeItems = true, CancellationToken ct = default)
    {
        var recordingRequest = request.Recording!;
        if (request.Days is { } days)
        {
            if (request.Schedule != null)
                throw CoordinationRules.Invalid("Chỉ chọn days hoặc schedule.");
            var ends = CoordinationRules.StageEnds(recordingRequest.StartDate!.Value,
                days.Record, days.Review, days.Redo, days.RedoReview, days.Reserve);
            request = request with { Schedule = new(ends[0], ends[1], ends[2], ends[3], ends[4]) };
            recordingRequest = recordingRequest with { Deadline = ends[^1] };
        }
        if (request.ReserveScriptIds is {Count: >0} reserve)
        {
            if (recordingRequest.ScriptIds?.Count != recordingRequest.TargetQty || recordingRequest.ScriptIds == null ||
                reserve.Concat(recordingRequest.ScriptIds).Distinct().Count()!=reserve.Count+recordingRequest.ScriptIds.Count)
                throw new UnprocessableException("invalid_reserve","Chọn đủ câu chính và câu dự phòng không trùng.");
            recordingRequest = recordingRequest with { ScriptIds=[..recordingRequest.ScriptIds,..reserve] };
        }
        var reviewRequest = request.Review!;
        if (recordingRequest.TaskType != TaskType.Recording || reviewRequest.TaskType != TaskType.Review)
            throw new CodeSwitchLabel.Services.Common.UnprocessableException(
                "task_type_mismatch", "recording phải có taskType Recording và review phải có taskType Review.");
        if (recordingRequest.WaveId != reviewRequest.WaveId)
            throw new CodeSwitchLabel.Services.Common.UnprocessableException(
                "task_wave_mismatch", "Hai task phải dùng cùng waveId hoặc cùng để trống.");

        if (recordingRequest.WaveId.HasValue && recordingRequest.ScriptIds is { Count: > 0 } &&
            !recordingRequest.FreePoolOnly && !recordingRequest.BatchId.HasValue &&
            !recordingRequest.SourceContributionTaskId.HasValue)
            recordingRequest = recordingRequest with { WarehouseWaveOnly = true };

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var userId = User.GetUserId();
        var isAdmin = User.IsInRole("Admin");
        var recording = await taskService.CreateAsync(recordingRequest, userId, isAdmin, ct, includeItems);
        var review = await taskService.CreateAsync(
            reviewRequest with { RecordingTaskId = recording.Summary.TaskId, Domain = reviewRequest.Domain ?? recording.Summary.Domain },
            userId, isAdmin, ct, includeItems);
        if (request.Schedule != null)
        {
            var schedule=await taskService.ScheduleAsync(recording.Summary.TaskId,request.Schedule,userId,isAdmin,ct);
            recording=recording with { RecordingStage=schedule, Summary=recording.Summary with {
                Stage=schedule.Stage, Deadline=request.Schedule.ReserveUntil??request.Schedule.FinalReviewUntil } };
        }
        var result = new RecordingReviewTasksDto(recording with {
            Summary=recording.Summary with { ReviewTaskId=review.Summary.TaskId },
            ReserveRemaining=await db.TaskScripts.CountAsync(i=>i.TaskId==recording.Summary.TaskId && i.Status==TaskScriptStatus.Buffer,ct)
        }, review);
        await transaction.CommitAsync(ct);
        return CreatedAtAction(nameof(Get), new { id = recording.Summary.TaskId }, result);
    }

    /// <summary>Tạo task Contribution và Review ghép cặp.</summary>
    /// <remarks>
    /// Task Review được liên kết riêng với task Contribution để Reviewer có thể xác định
    /// task đóng góp tương ứng. Hai task phải cùng thuộc một wave; cả hai có thể độc lập
    /// nếu cùng gửi waveId null.
    /// Mặc định phản hồi có kèm danh sách `items`; thêm `?includeItems=false` để nhận phản hồi gọn hơn.
    ///
    /// Dùng mã nhiệm vụ duyệt để tra các đóng góp của nhiệm vụ ghép cặp. Khi đối chiếu tiến độ viết và duyệt,
    /// giữ riêng hai ID.
    /// </remarks>
    [HttpPost("contribution-review")]
    [Authorize(Roles = "TaskManager,Admin")]
    [ProducesResponseType(typeof(ContributionReviewTasksDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<ContributionReviewTasksDto>> CreateContributionReview(
        [FromBody] CreateContributionReviewTasksRequest request, [FromQuery] bool includeItems = true, CancellationToken ct = default)
    {
        var contributionRequest = request.Contribution!;
        if (request.Days is { } days)
        {
            if (request.Schedule != null)
                throw CoordinationRules.Invalid("Chỉ chọn days hoặc schedule.");
            var ends = CoordinationRules.StageEnds(contributionRequest.StartDate!.Value,
                days.Write, days.Review);
            request = request with { Schedule = new(ends[0], ends[1]) };
            contributionRequest = contributionRequest with { Deadline = ends[^1] };
        }
        var reviewRequest = request.Review!;
        if (contributionRequest.TaskType != TaskType.Contribution || reviewRequest.TaskType != TaskType.Review)
            throw new CodeSwitchLabel.Services.Common.UnprocessableException(
                "task_type_mismatch", "contribution phải có taskType Contribution và review phải có taskType Review.");
        if (contributionRequest.WaveId != reviewRequest.WaveId)
            throw new CodeSwitchLabel.Services.Common.UnprocessableException(
                "task_wave_mismatch", "Hai task phải cùng thuộc một waveId để ghép cặp.");

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var userId = User.GetUserId();
        var isAdmin = User.IsInRole("Admin");
        var contribution = await taskService.CreateAsync(contributionRequest, userId, isAdmin, ct, includeItems);
        var review = await taskService.CreateAsync(reviewRequest with { WaveId = contribution.Summary.WaveId }, userId, isAdmin, ct, includeItems);
        if (!string.Equals(contribution.Summary.Domain, review.Summary.Domain, StringComparison.OrdinalIgnoreCase))
            throw new CodeSwitchLabel.Services.Common.UnprocessableException(
                "task_domain_mismatch", "Hai task ghép cặp phải cùng chủ đề.");

        var reviewTask = await db.WorkTasks.SingleAsync(task => task.TaskId == review.Summary.TaskId, ct);
        reviewTask.ContributionTaskId = contribution.Summary.TaskId;
        if(request.Schedule!=null)
        {
            var root=await db.WorkTasks.SingleAsync(t=>t.TaskId==contribution.Summary.TaskId,ct);
            CodeSwitchLabel.Services.WorkTasks.CoordinationRules.SetContribution(root,request.Schedule,
                HttpContext.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow());
            reviewTask.EnforceDeadline=false;
            contribution=contribution with { Summary=contribution.Summary with { Stage=root.CoordinationStage,Deadline=root.Deadline } };
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        var result = new ContributionReviewTasksDto(
            contribution, review with { ContributionTaskId = contribution.Summary.TaskId });
        return CreatedAtAction(nameof(Get), new { id = contribution.Summary.TaskId }, result);
    }

    /// <summary>Danh sách task, có lọc và phân trang.</summary>
    /// <remarks>
    /// Sắp theo hạn gần nhất trước. <c>overdue=true</c> chỉ lấy task **còn đang làm** mà đã quá hạn —
    /// task đã xong hay đã huỷ thì không tính là trễ.
    ///
    /// `?sort=` nhận `taskId`, `deadline`, `status`, `taskType`, `createdAt`, `targetQty`;
    /// `?dir=asc|desc` (mặc định `asc`). Bỏ trống `sort` thì ra hạn gần nhất trước, task không đặt hạn ở cuối —
    /// sắp theo `deadline` cũng giữ nguyên quy tắc đó ở cả hai chiều.
    ///
    /// Dùng bộ lọc quá hạn để tìm phần việc cần can thiệp. Khi cần cả nhiệm vụ còn hạn và quá hạn, kiểm tra
    /// tùy chọn `includeOverdue` trước khi so sánh tổng.
    /// </remarks>
    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<TaskListItemDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<TaskListItemDto>>> Search(
        [FromQuery] TaskSearchRequest request, CancellationToken ct)
        => Ok(await taskService.SearchAsync(request, User.GetUserId(), User.IsInRole("Admin"), ct));

    /// <summary>Chi tiết task: tiến độ, toàn bộ lịch sử giao việc, và từng mục.</summary>
    /// <remarks>
    /// Trả toàn bộ mục của task kèm trạng thái từng mục và người nhận. Trả 404 nếu task không tồn tại.
    /// Task Manager/Admin xem được mọi task; người nhận chỉ xem task đang giao cho mình.
    ///
    /// Kiểm tra người nhận, mục đã hoàn thành và mục còn chờ trước khi điều chỉnh chỉ tiêu. Lấy mã mục từ
    /// danh sách trả về cho thao tác gỡ.
    /// </remarks>
    [HttpGet("{id:long}")]
    [ProducesResponseType(typeof(TaskDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<TaskDetailDto>> Get(long id, CancellationToken ct)
        => Ok(await taskService.GetAsync(id, User.GetUserId(), User.IsInRole("Admin"), ct));

    /// <summary>Sửa mô tả, chỉ tiêu, hạn, hoặc đổi trạng thái bằng tay. Trường nào để trống thì giữ nguyên.</summary>
    /// <remarks>
    /// Task đã giao thì chỉ tiêu không được vượt số mục còn làm được.
    /// Nâng chỉ tiêu của task đã Completed thì task **tự mở lại**; hạ chỉ tiêu có thể làm task xong ngay.
    /// Task **chưa có người nhận** thì cứ đặt chỉ tiêu trước, thêm mục vào sau — cùng luật
    /// cũ khi còn trạng thái `Draft`, nay hỏi bằng "đã giao cho ai chưa" thay vì hỏi trạng thái.
    ///
    /// gửi kèm `status` để Task Manager đổi trạng thái bằng tay —
    /// `InProgress` (mở lại task đã xong), `Completed` (chốt sớm) hoặc `Cancelled` (dừng).
    /// Chọn `Cancelled` thì mọi lượt giao đang hoạt động cũng chuyển sang `cancelled`, y hệt nút Huỷ.
    /// Giá trị bấm tay được giữ tới khi có việc thật đổi chỉ tiêu hoặc nộp bản ghi/duyệt —
    /// lúc đó hệ thống tính lại và có thể ghi đè. Sửa mô tả, hạn hay chủ đề không đụng tới nó.
    /// Phản hồi mặc định có kèm danh sách `items`; thêm `?includeItems=false` để nhận phản hồi gọn hơn.
    ///
    /// So sánh chỉ tiêu mới với số mục còn khả dụng và khối lượng đã giao. Nếu thiếu nguồn, bổ sung mục thích
    /// hợp rồi mới tăng chỉ tiêu.
    /// </remarks>
    [HttpPatch("{id:long}")]
    [ProducesResponseType(typeof(TaskDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<TaskDetailDto>> Update(
        long id, [FromBody] UpdateTaskRequest request, [FromQuery] bool includeItems = true, CancellationToken ct = default)
        => Ok(await taskService.UpdateAsync(id, request, ct, User.GetUserId(), User.IsInRole("Admin"), includeItems));

    /// <summary>Thêm mục vào task — chọn tay, hoặc để hệ thống tự lấp.</summary>
    /// <remarks>
    /// Gửi **đúng một** trong hai:
    ///
    /// - <c>{ "ids": ["s_211000001"] }</c> — mã cặp câu với task thu âm, mã bản ghi với task duyệt.
    /// - <c>{ "autoFill": { "count": 10, "domain": "ItTechnology" } }</c> — task thu âm, cố thêm tối đa 10 mục hợp lệ theo chủ đề; chủ đề phải khớp task.
    /// - <c>{ "autoFill": { "count": 10, "speakerId": 6 } }</c> — task duyệt, cố thêm tối đa 10 mục hợp lệ theo người đọc.
    ///
    /// Mục không hợp lệ **không làm hỏng cả request**: phần hợp lệ vẫn được thêm,
    /// phần bị loại nằm trong <c>skipped</c> kèm lý do.
    ///
    /// Tự lấp cho task thu âm lấy theo `script_id` (cũ nhất trước), lọc theo chủ đề nếu có.
    /// Task đã có người nhận thì tự lấp tránh script người đó đã thu, đã bỏ qua, hoặc đang có trong task khác.
    /// Tự lấp cho task duyệt lấy bản **cũ nhất trước**, không lấy bản do chính người nhận thu.
    /// Phản hồi mặc định có kèm danh sách `items`; thêm `?includeItems=false` để nhận phản hồi gọn hơn.
    ///
    /// Chọn loại ID theo nội dung nhiệm vụ. Sau khi thêm, đọc lại danh sách items để xác nhận mỗi mục được
    /// đưa vào đúng task.
    /// </remarks>
    [HttpPost("{id:long}/items")]
    [ProducesResponseType(typeof(AddTaskItemsResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<AddTaskItemsResult>> AddItems(
        long id, [FromBody] AddTaskItemsRequest request, [FromQuery] bool includeItems = true, CancellationToken ct = default)
        => Ok(await taskService.AddItemsAsync(id, request, ct, User.GetUserId(), User.IsInRole("Admin"), includeItems));

    /// <summary>Gỡ một mục chưa làm khỏi task.</summary>
    /// <remarks>
    /// Chỉ gỡ được mục còn chờ trong task chưa hoàn thành. Mục đã xong hay đã bị bỏ qua thì giữ lại để còn dấu vết công việc.
    /// Phản hồi mặc định có kèm danh sách `items`; thêm `?includeItems=false` để nhận phản hồi gọn hơn.
    ///
    /// Kiểm tra trạng thái mục ngay trước khi gỡ. Nếu người nhận vừa hoàn tất mục đó, cập nhật tiến độ thay
    /// vì tiếp tục gửi yêu cầu cũ.
    /// </remarks>
    [HttpDelete("{id:long}/items/{itemId}")]
    [ProducesResponseType(typeof(TaskDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<TaskDetailDto>> RemoveItem(
        long id, string itemId, [FromQuery] bool includeItems = true, CancellationToken ct = default)
        => Ok(await taskService.RemoveItemAsync(id, itemId, ct, User.GetUserId(), User.IsInRole("Admin"), includeItems));

    /// <summary>Giao task cho một hoặc nhiều người.</summary>
    /// <remarks>
    /// body `{ "userIds": [6, 7] }` — một task giao được cho NHIỀU người
    /// cùng lúc. Người đang nhận không bị đuổi, lượt giao của họ giữ nguyên `active`.
    /// Trước đây giao là điều phối lại: lượt giao cũ chuyển sang `reassigned`.
    ///
    /// Chỉ tiêu là của CẢ NHÓM: task chỉ tiêu 100 giao cho 3 người vẫn là 100 câu,
    /// backend chia quota lần lượt 34/33/33. Người đã có mặt trong `userIds` bị bỏ qua
    /// chứ không báo lỗi, nhưng quota của cả nhóm được chia lại khi có người mới.
    ///
    /// giao task không còn làm đổi trạng thái nữa — task đã là `InProgress` ngay từ
    /// lúc tạo. Trạng thái chỉ đổi khi đạt chỉ tiêu, khi bị huỷ, hoặc khi Task Manager bấm tay.
    /// Phản hồi mặc định có kèm danh sách `items`; thêm `?includeItems=false` để nhận phản hồi gọn hơn.
    ///
    /// Dùng khi cần giao cùng nhiệm vụ cho danh sách người nhận. Nếu mỗi người có chỉ tiêu riêng, dùng thao
    /// tác assignments và khai báo số lượng từng người.
    /// </remarks>
    [HttpPost("{id:long}/assign")]
    [ProducesResponseType(typeof(TaskDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<TaskDetailDto>> Assign(
        long id, [FromBody] AssignTaskRequest request, [FromQuery] bool includeItems = true, CancellationToken ct = default)
        => Ok(await taskService.AssignAsync(id, [.. request.UserIds], ct, User.GetUserId(), User.IsInRole("Admin"), includeItems));

    /// <summary>Thay toàn bộ người nhận đang hoạt động và đặt quota từng người.</summary>
    /// <remarks>
    /// Body: `{ "assignments": [{ "userId": 6, "targetQty": 30 }, { "userId": 7 }] }`.
    /// Với nhiệm vụ báo lỗi, bắt buộc gửi proposalIds gồm các câu cần giao hoặc giao lại.
    /// Người không còn trong danh sách chuyển sang `reassigned` (giữ lịch sử); người mới được thêm.
    ///
    /// `targetQty` để trống thì backend chia đều phần chỉ tiêu còn lại sau khi trừ các quota
    /// đã gửi; điền đủ tất cả thì tổng phải bằng đúng chỉ tiêu task. Mỗi người ít nhất 1.
    /// Với task thu âm và task duyệt ngoài đợt, tổng quota cũng không được vượt số mục người
    /// nhận làm được.
    /// Với task thu âm hoặc đóng góp, dùng `pairedReviewers` để đồng thời cập nhật phân công task duyệt ghép cặp.
    /// Nếu chưa có task duyệt, hệ thống tạo task mới dựa trên task nguồn đã có hạn nộp.
    /// Phản hồi mặc định có kèm danh sách `items`; thêm `?includeItems=false` để nhận phản hồi gọn hơn.
    ///
    /// Cộng chỉ tiêu của các dòng và so sánh với phần việc có thể giao. Sau khi lưu, đối chiếu chỉ tiêu cá
    /// nhân trên từng phân công.
    /// </remarks>
    [HttpPut("{id:long}/assignments")]
    [ProducesResponseType(typeof(TaskDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<TaskDetailDto>> SetAssignments(
        long id, [FromBody] SetTaskAssignmentsRequest request, [FromQuery] bool includeItems = true, CancellationToken ct = default)
    {
        var userId = User.GetUserId();
        var isAdmin = User.IsInRole("Admin");
        if (request.Reviewers is {Count:>0} && request.PairedReviewers==null &&
            await db.WorkTasks.AnyAsync(t=>t.TaskId==id && (t.ParentTaskId!=null || t.CoordinationStage!=null) &&
              db.WorkTasks.Any(r=>r.RecordingTaskId==id || r.ContributionTaskId==id),ct))
            request=request with {PairedReviewers=request.Reviewers,Reviewers=null};
        if (request.PairedReviewers is null)
            return Ok(await taskService.SetAssignmentsAsync(id, request, ct, userId, isAdmin, includeItems));

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var source = await taskService.SetAssignmentsAsync(id, request, ct, userId, isAdmin, includeItems);
        var summary = source.Summary;
        if (summary.TaskType is not (TaskType.Recording or TaskType.Contribution) ||
            request.PairedReviewers.Count == 0 || request.RecordingTaskId.HasValue || request.Reviewers is not null)
            throw new UnprocessableException("paired_review_assignments_invalid", "Chỉ chia nhiệm vụ duyệt ghép cặp cho nhiệm vụ thu âm hoặc đóng góp.");

        var recording = summary.TaskType == TaskType.Recording;
        var review = await db.WorkTasks.AsNoTracking().SingleOrDefaultAsync(t =>
            recording ? t.RecordingTaskId == id : t.ContributionTaskId == id, ct);
        if (review?.Status == WorkTaskStatus.Cancelled)
            throw new UnprocessableException("paired_review_cancelled", "Nhiệm vụ duyệt ghép cặp đã bị huỷ.");

        var reviewId = review?.TaskId;
        if (!reviewId.HasValue)
        {
            if (!summary.Deadline.HasValue)
                throw new UnprocessableException("review_deadline_required", "Đặt hạn cho nhiệm vụ nguồn trước khi giao duyệt.");
            var name = $"Duyệt · {summary.Description ?? $"#{id}"}";
            var created = await taskService.CreateAsync(new CreateTaskRequest
            {
                TaskType = TaskType.Review,
                WaveId = summary.WaveId,
                Domain = summary.Domain,
                ManagerId = summary.ManagerId,
                Description = name.Length <= 1000 ? name : name[..1000],
                TargetQty = summary.Progress.TargetQty,
                StartDate = summary.StartDate,
                Deadline = summary.Deadline,
                RecordingTaskId = recording ? id : null,
                ContributionTaskId = recording ? null : id
            }, userId, isAdmin, ct, includeItems: false);
            reviewId = created.Summary.TaskId;
        }

        await taskService.SetAssignmentsAsync(reviewId.Value, new SetTaskAssignmentsRequest
        {
            // Legacy clients send the source size for everyone to request automatic sharing.
            Assignments = recording && request.PairedReviewers.All(r => r.TargetQty == summary.Progress.TargetQty)
                ? request.PairedReviewers.Select(r => r with { TargetQty = null }).ToList()
                : request.PairedReviewers
        }, ct, userId, isAdmin, includeItems: false);
        await transaction.CommitAsync(ct);
        return Ok(source);
    }

    /// <summary>gỡ một người khỏi task.</summary>
    /// <remarks>
    /// Lượt giao chuyển sang `reassigned` chứ không bị xoá, nên vẫn xem được ai từng nhận.
    /// Không gỡ được người nhận cuối cùng khi task đã có việc — làm vậy thì không ai làm
    /// tiếp được, dữ liệu đã làm thì còn nguyên nhưng không ai dùng. Muốn dừng hẳn thì dùng Huỷ.
    /// Phản hồi mặc định có kèm danh sách `items`; thêm `?includeItems=false` để nhận phản hồi gọn hơn.
    ///
    /// Chọn đúng `userId` trong danh sách phân công của task. Sau khi rút, tra phần việc còn thiếu để quyết
    /// định có cần phân cho người khác.
    /// </remarks>
    [HttpDelete("{id:long}/assign/{userId:long}")]
    [ProducesResponseType(typeof(TaskDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<TaskDetailDto>> Unassign(
        long id, long userId, [FromQuery] bool includeItems = true, CancellationToken ct = default)
        => Ok(await taskService.UnassignAsync(id, userId, ct, User.GetUserId(), User.IsInRole("Admin"), includeItems));

    /// <summary>Gắn task vào đợt (attach), chuyển giữa các đợt (move), hoặc gỡ ra (detach khi waveId null).</summary>
    /// <remarks>
    /// Task độc lập chỉ người tạo hoặc Admin được gắn; task đang gắn thì phải là Task Manager
    /// sở hữu đợt cũ (hoặc Admin). Gắn vào đợt kiểm tra quota + khung hạn như lúc tạo.
    /// Phản hồi mặc định có kèm danh sách `items`; thêm `?includeItems=false` để nhận phản hồi gọn hơn.
    ///
    /// Đối chiếu người phụ trách và mã đợt đích trước khi chuyển. Sau khi gắn, mở chi tiết đợt để kiểm tra
    /// nhiệm vụ đã xuất hiện trong danh sách.
    /// </remarks>
    [HttpPatch("{id:long}/wave")]
    [ProducesResponseType(typeof(TaskDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<TaskDetailDto>> Attach(
        long id, [FromBody] AttachTaskRequest request, [FromQuery] bool includeItems = true, CancellationToken ct = default)
        => Ok(await taskService.AttachAsync(id, request.WaveId, ct, User.GetUserId(), User.IsInRole("Admin"), includeItems));

    /// <summary>Huỷ task.</summary>
    /// <remarks>
    /// nút này và `PATCH /api/tasks/{id}` với `status = "Cancelled"` là CÙNG một việc
    /// — cả hai gọi chung một hàm, nên không thể xảy ra tình trạng một đường huỷ lượt giao còn
    /// đường kia không.
    ///
    /// Task đã huỷ không mở lại được và không sửa được nữa. Các mục giữ nguyên để còn dấu vết,
    /// nhưng không còn giữ chỗ — bản ghi trong đó lại được thêm vào task khác.
    /// Task đã Completed thì không huỷ được (dùng `status = "InProgress"` để mở lại rồi huỷ).
    /// Phản hồi mặc định có kèm danh sách `items`; thêm `?includeItems=false` để nhận phản hồi gọn hơn.
    ///
    /// Chọn một trong hai cách hủy và kiểm tra trạng thái trả về. Nếu chỉ cần đổi người thực hiện, rút phân
    /// công của người đó thay vì hủy toàn bộ nhiệm vụ.
    /// </remarks>
    [HttpPost("{id:long}/cancel")]
    [ProducesResponseType(typeof(TaskDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<TaskDetailDto>> Cancel(
        long id, [FromQuery] bool includeItems = true, CancellationToken ct = default)
        => Ok(await taskService.CancelAsync(id, ct, User.GetUserId(), User.IsInRole("Admin"), includeItems));

    // Xoá cứng nhiệm vụ đã gỡ khỏi đợt (chưa có dữ liệu nộp thật)
    /// <summary>Xoá nhiệm vụ. Chỉ xoá được task đã gỡ khỏi đợt và chưa có dữ liệu nộp/duyệt thật.</summary>
    /// <remarks>
    /// Việc xoá không khôi phục được. Trả 403 nếu người gọi không phải Admin hoặc không được phép,
    /// 409 nếu task đã có dữ liệu nộp/duyệt thật hoặc chưa được gỡ khỏi đợt.
    ///
    /// Kiểm tra đúng mã và người phụ trách trước khi xác nhận. Nếu cần giữ nhiệm vụ để tra cứu về sau, cân
    /// nhắc thao tác hủy.
    /// </remarks>
    [HttpDelete("{id:long}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        await taskService.DeleteAsync(id, ct, User.GetUserId(), User.IsInRole("Admin"));
        return NoContent();
    }

    /// <summary>Danh sách video đã phiên âm và đang chờ duyệt transcript để đưa vào task video.</summary>
    /// <remarks>
    /// Video chỉ xuất hiện nếu chưa thuộc task video đang chạy. Dùng `warehouseOnly=true` để áp dụng thêm điều kiện sẵn sàng và phạm vi của kho video.
    ///
    /// Chọn video theo phạm vi kho hiện tại. Nếu một nguồn không còn xuất hiện khi làm mới, kiểm tra xem đã
    /// có nhiệm vụ khác nhận nguồn đó chưa.
    /// </remarks>
    [HttpGet("assignable-videos")]
    [ProducesResponseType(typeof(IReadOnlyList<SourceVideoListItem>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<SourceVideoListItem>>> AssignableVideos(
        CancellationToken ct, [FromQuery] bool warehouseOnly = false)
    {
        var source = warehouseOnly
            ? TaskRepository.AssignableWarehouseVideos(db, User.IsInRole("Admin") ? null : User.GetUserId())
            : db.SourceVideos;
        var videos = await source.AsNoTracking()
            .Include(v => v.Submitter)
            .Where(v => v.Status == SourceVideoStatus.ReadyForTranscriptReview)
            .Where(v => !db.TaskVideos.Any(tv =>
                tv.SourceVideoId == v.SourceVideoId &&
                tv.Status != TaskVideoStatus.Reviewed &&
                tv.Status != TaskVideoStatus.Reassigned &&
                tv.Status != TaskVideoStatus.Cancelled))
            .OrderByDescending(v => v.CreatedAt)
            .Select(v => new SourceVideoListItem(
                v.SourceVideoId, v.YoutubeUrl, v.Title, v.DurationSec, v.Status,
                v.ErrorMessage, v.Attempts, v.Segments.Count,
                v.Submitter.FullName, v.CreatedAt, v.ApprovedAt,
                v.TranscriptAssignedTo, v.LabelsAssignedTo))
            .ToListAsync(ct);
        return Ok(videos);
    }

    /// <summary>Xem tải công việc của Speaker hoặc Reviewer.</summary>
    /// <remarks>
    /// Chọn role=Speaker hoặc role=Reviewer. Số nhiệm vụ đang làm và đang chờ tính trên toàn hệ thống.
    /// Chỉ trả chi tiết nhiệm vụ thuộc quyền quản lý. Tỉ lệ của Reviewer chỉ tính quyết định duyệt bản ghi.
    /// </remarks>
    [HttpGet("people")]
    [ProducesResponseType(typeof(IReadOnlyList<TaskPersonDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyList<TaskPersonDto>>> People(
        [FromQuery, BindRequired] RoleName role, CancellationToken ct)
    {
        if (role is not (RoleName.Speaker or RoleName.Reviewer))
            return BadRequest("Choose Speaker or Reviewer.");
        return Ok(await taskService.GetPeopleAsync(role, User.GetUserId(), User.IsInRole("Admin"), ct));
    }

    /// <summary>Danh sách người có thể giao việc theo loại task.</summary>
    /// <remarks>
    /// Chỉ trả người đang hoạt động và đúng vai. Thông tin gồm liên hệ, số task và chỉ tiêu đang nhận để hỗ trợ phân công.
    ///
    /// Đối chiếu tải công việc và hạn của các nhiệm vụ đang làm trước khi chọn người nhận. Tra lại danh sách
    /// mỗi khi đổi loại nhiệm vụ.
    /// </remarks>
    [SharedRead]
    [HttpGet("assignable-users")]
    [ProducesResponseType(typeof(IReadOnlyList<AssignableUserDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<AssignableUserDto>>> AssignableUsers(
        [FromQuery, BindRequired] TaskType taskType, CancellationToken ct)
        => Ok(await taskService.GetAssignableUsersAsync(taskType, ct));

    /// <summary>Tổng hợp theo từng người đang nhận việc.</summary>
    /// <remarks>
    /// Mỗi người: số task đang làm, tổng chỉ tiêu, tổng đã xong, phần trăm, số task quá hạn.
    /// Dùng để Task Manager thấy ai đang quá tải hay chậm trước khi giao thêm.
    ///
    /// Tra danh sách nhiệm vụ để xem từng phân công cụ thể.
    /// </remarks>
    [SharedRead]
    [HttpGet("by-assignee")]
    [ProducesResponseType(typeof(IReadOnlyList<AssigneeSummaryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<AssigneeSummaryDto>>> ByAssignee(CancellationToken ct)
        => Ok(await taskService.GetAssigneeSummaryAsync(ct));

    /// <summary>Tổng quan trang chủ Task Manager: đợt phụ trách, tải từng người, task còn chạy.</summary>
    /// <remarks>
    /// Dùng cho dashboard của Task Manager/Admin: danh sách đợt phụ trách, khối lượng của từng người
    /// và số task còn chạy. Trả 403 nếu không phải Task Manager/Admin.
    ///
    /// Dùng để chọn đợt hoặc người cần theo dõi sâu hơn. Đối chiếu bảng phân công theo người nhận khi tổng
    /// tiến độ không xác định được phần việc đang chậm.
    /// </remarks>
    [HttpGet("/api/task-manager/overview")]
    [ProducesResponseType(typeof(TaskManagerOverviewDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<TaskManagerOverviewDto>> Overview(CancellationToken ct)
        => Ok(await taskService.GetManagerOverviewAsync(User.GetUserId(), User.IsInRole("Admin"), ct));
}
