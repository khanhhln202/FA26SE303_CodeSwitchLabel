using CodeSwitchLabel.Api.Infrastructure;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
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
///   duyệt mù tối đa 3 lượt của 3 người khác nhau và chốt ngay khi một bên đủ 2 phiếu, nên mục không gắn với "vòng 1".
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
public class TasksController(ITaskService taskService, CodeSwitchLabelDbContext db, TimeProvider clock) : ControllerBase
{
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
    ///   các vị trí còn thiếu bằng video sẵn sàng mới nhất. Task Video bắt buộc có đúng 2–3 video: ngoài khoảng
    ///   này backend trả `422 video_task_size_invalid`; thiếu video sẵn sàng trả
    ///   `422 video_task_insufficient_videos`. Nếu bỏ `targetQty`, chỉ các `videoIds` được chọn
    ///   mới được thêm và chỉ tiêu bằng số đó. Video được chọn phải chưa thuộc task khác.
    ///
    /// `waveId` là tùy chọn. Task gắn chiến dịch phải thuộc cùng chủ đề và hạn nằm trong khoảng
    /// ngày của chiến dịch; task độc lập bỏ qua hai ràng buộc này. Hạn có thể gửi kèm múi giờ,
    /// ví dụ `2026-09-30T17:00:00+07:00`; backend lưu UTC. `startDate`, `enforceDeadline` và
    /// `description` là tùy chọn.
    ///
    /// Không gửi `assigneeUserIds` thì task được tạo rỗng và có thể giao người sau.
    /// Lỗi race do vượt quota hoặc khung hạn trả 422 với mã
    /// `task_target_exceeds_wave` hoặc `task_deadline_outside_wave`.
    /// </remarks>
    [HttpPost]
    [Authorize(Roles = "TaskManager,Admin")]
    [ProducesResponseType(typeof(TaskDetailDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<TaskDetailDto>> Create(
        [FromBody] CreateTaskRequest request, CancellationToken ct)
    {
        var created = await taskService.CreateAsync(request, User.GetUserId(), User.IsInRole("Admin"), ct);
        return CreatedAtAction(nameof(Get), new { id = created.Summary.TaskId }, created);
    }

    /// <summary>Danh sách task, có lọc và phân trang.</summary>
    /// <remarks>
    /// Sắp theo hạn gần nhất trước. <c>overdue=true</c> chỉ lấy task **còn đang làm** mà đã quá hạn —
    /// task đã xong hay đã huỷ thì không tính là trễ.
    ///
    /// `?sort=` nhận `taskId`, `deadline`, `status`, `taskType`, `createdAt`, `targetQty`;
    /// `?dir=asc|desc` (mặc định `asc`). Bỏ trống `sort` thì ra hạn gần nhất trước, task không đặt hạn ở cuối —
    /// sắp theo `deadline` cũng giữ nguyên quy tắc đó ở cả hai chiều.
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
    /// </remarks>
    [HttpPatch("{id:long}")]
    [ProducesResponseType(typeof(TaskDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<TaskDetailDto>> Update(
        long id, [FromBody] UpdateTaskRequest request, CancellationToken ct)
        => Ok(await taskService.UpdateAsync(id, request, ct, User.GetUserId(), User.IsInRole("Admin")));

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
    /// </remarks>
    [HttpPost("{id:long}/items")]
    [ProducesResponseType(typeof(AddTaskItemsResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<AddTaskItemsResult>> AddItems(
        long id, [FromBody] AddTaskItemsRequest request, CancellationToken ct)
        => Ok(await taskService.AddItemsAsync(id, request, ct, User.GetUserId(), User.IsInRole("Admin")));

    /// <summary>Gỡ một mục chưa làm khỏi task.</summary>
    /// <remarks>
    /// Chỉ gỡ được mục còn chờ trong task chưa hoàn thành. Mục đã xong hay đã bị bỏ qua thì giữ lại để còn dấu vết công việc.
    /// </remarks>
    [HttpDelete("{id:long}/items/{itemId}")]
    [ProducesResponseType(typeof(TaskDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<TaskDetailDto>> RemoveItem(long id, string itemId, CancellationToken ct)
        => Ok(await taskService.RemoveItemAsync(id, itemId, ct, User.GetUserId(), User.IsInRole("Admin")));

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
    /// </remarks>
    [HttpPost("{id:long}/assign")]
    [ProducesResponseType(typeof(TaskDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<TaskDetailDto>> Assign(
        long id, [FromBody] AssignTaskRequest request, CancellationToken ct)
        => Ok(await taskService.AssignAsync(id, [.. request.UserIds], ct, User.GetUserId(), User.IsInRole("Admin")));

    /// <summary>Thay toàn bộ người nhận đang hoạt động và đặt quota từng người.</summary>
    /// <remarks>
    /// Body: `{ "assignments": [{ "userId": 6, "targetQty": 30 }, { "userId": 7 }] }`.
    /// Người không còn trong danh sách chuyển sang `reassigned` (giữ lịch sử); người mới được thêm.
    ///
    /// `targetQty` để trống thì backend chia đều phần chỉ tiêu còn lại sau khi trừ các quota
    /// đã gửi; điền đủ tất cả thì tổng phải bằng đúng chỉ tiêu task. Mỗi người ít nhất 1.
    /// Với task thu âm và task duyệt ngoài đợt, tổng quota cũng không được vượt số mục người
    /// nhận làm được.
    /// </remarks>
    [HttpPut("{id:long}/assignments")]
    [ProducesResponseType(typeof(TaskDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<TaskDetailDto>> SetAssignments(
        long id, [FromBody] SetTaskAssignmentsRequest request, CancellationToken ct)
        => Ok(await taskService.SetAssignmentsAsync(
            id, request, ct, User.GetUserId(), User.IsInRole("Admin")));

    /// <summary>gỡ một người khỏi task.</summary>
    /// <remarks>
    /// Lượt giao chuyển sang `reassigned` chứ không bị xoá, nên vẫn xem được ai từng nhận.
    /// Không gỡ được người nhận cuối cùng khi task đã có việc — làm vậy thì không ai làm
    /// tiếp được, dữ liệu đã làm thì còn nguyên nhưng không ai dùng. Muốn dừng hẳn thì dùng Huỷ.
    /// </remarks>
    [HttpDelete("{id:long}/assign/{userId:long}")]
    [ProducesResponseType(typeof(TaskDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<TaskDetailDto>> Unassign(long id, long userId, CancellationToken ct)
        => Ok(await taskService.UnassignAsync(id, userId, ct, User.GetUserId(), User.IsInRole("Admin")));

    /// <summary>Gắn task vào đợt (attach), chuyển giữa các đợt (move), hoặc gỡ ra (detach khi waveId null).</summary>
    /// <remarks>
    /// Task độc lập chỉ người tạo hoặc Admin được gắn; task đang gắn thì phải là Task Manager
    /// sở hữu đợt cũ (hoặc Admin). Gắn vào đợt kiểm tra quota + khung hạn như lúc tạo.
    /// </remarks>
    [HttpPatch("{id:long}/wave")]
    [ProducesResponseType(typeof(TaskDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<TaskDetailDto>> Attach(
        long id, [FromBody] AttachTaskRequest request, CancellationToken ct)
        => Ok(await taskService.AttachAsync(id, request.WaveId, ct, User.GetUserId(), User.IsInRole("Admin")));

    /// <summary>Huỷ task.</summary>
    /// <remarks>
    /// nút này và `PATCH /api/tasks/{id}` với `status = "Cancelled"` là CÙNG một việc
    /// — cả hai gọi chung một hàm, nên không thể xảy ra tình trạng một đường huỷ lượt giao còn
    /// đường kia không.
    ///
    /// Task đã huỷ không mở lại được và không sửa được nữa. Các mục giữ nguyên để còn dấu vết,
    /// nhưng không còn giữ chỗ — bản ghi trong đó lại được thêm vào task khác.
    /// Task đã Completed thì không huỷ được (dùng `status = "InProgress"` để mở lại rồi huỷ).
    /// </remarks>
    [HttpPost("{id:long}/cancel")]
    [ProducesResponseType(typeof(TaskDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<TaskDetailDto>> Cancel(long id, CancellationToken ct)
        => Ok(await taskService.CancelAsync(id, ct, User.GetUserId(), User.IsInRole("Admin")));

    // Xoá cứng nhiệm vụ đã gỡ khỏi đợt (chưa có dữ liệu nộp thật)
    /// <summary>Xoá nhiệm vụ. Chỉ xoá được task đã gỡ khỏi đợt và chưa có dữ liệu nộp/duyệt thật.</summary>
    /// <remarks>
    /// Việc xoá không khôi phục được. Trả 403 nếu người gọi không phải Admin hoặc không được phép,
    /// 409 nếu task đã có dữ liệu nộp/duyệt thật hoặc chưa được gỡ khỏi đợt.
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

    /// <summary>Những người giao được một loại task, kèm khối lượng đang nhận.</summary>
    /// <remarks>
    /// Chỉ trả người **đang hoạt động** và **đúng vai**:
    /// task thu âm là Speaker, task duyệt là Reviewer. Kèm số task, tổng quota đang chạy,
    /// email và số điện thoại để bảng phân công rộng hiển thị đủ cột.
    /// </remarks>
    /// <summary>Danh sách video đã phiên âm và đang chờ duyệt transcript để đưa vào task video.</summary>
    /// <remarks>Video chỉ xuất hiện nếu chưa thuộc task video đang chạy.</remarks>
    [HttpGet("assignable-videos")]
    [ProducesResponseType(typeof(IReadOnlyList<SourceVideoListItem>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<SourceVideoListItem>>> AssignableVideos(CancellationToken ct)
    {
        var videos = await db.SourceVideos.AsNoTracking()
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

    /// <summary>Xem các video đã gắn với task video.</summary>
    /// <remarks>Trả danh sách video kèm trạng thái và Reviewer đang phụ trách từng video.</remarks>
    [HttpGet("{id:long}/videos")]
    [ProducesResponseType(typeof(IReadOnlyList<TaskVideoDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<TaskVideoDto>>> GetTaskVideos(long id, CancellationToken ct)
    {
        var task = await db.WorkTasks.AsNoTracking().SingleOrDefaultAsync(t => t.TaskId == id, ct);
        if (task is null) return NotFound();
        var rows = await db.TaskVideos.AsNoTracking()
            .Where(tv => tv.TaskId == id)
            .Include(tv => tv.Video)
            .Include(tv => tv.TranscriptReviewer)
            .Include(tv => tv.LabelsReviewer)
            .OrderBy(tv => tv.IncludedAt)
            .Select(tv => new TaskVideoDto(
                tv.SourceVideoId, tv.Video.YoutubeUrl, tv.Video.Title, tv.Status,
                tv.TranscriptReviewerUserId,
                tv.TranscriptReviewer != null ? tv.TranscriptReviewer.FullName : null,
                tv.IncludedAt,
                tv.TranscriptReviewerUserId,
                tv.TranscriptReviewer != null ? tv.TranscriptReviewer.FullName : null,
                tv.LabelsReviewerUserId,
                tv.LabelsReviewer != null ? tv.LabelsReviewer.FullName : null,
                (int)(tv.Video.DurationSec ?? 0),
                tv.Video.Segments.Count))
            .ToListAsync(ct);
        return Ok(rows);
    }

    /// <summary>Gán mỗi video cho Reviewer transcript và Reviewer nhãn.</summary>
    /// <remarks>Chỉ chọn video chưa duyệt transcript. Tiến độ task đếm video đã hoàn thành cả hai bước.</remarks>
    [HttpPut("{id:long}/videos")]
    [Authorize(Roles = "TaskManager,Admin")]
    [ProducesResponseType(typeof(IReadOnlyList<TaskVideoDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<IReadOnlyList<TaskVideoDto>>> SetTaskVideos(
        long id, [FromBody] SetTaskVideosRequest request, CancellationToken ct)
    {
        var task = await db.WorkTasks.SingleOrDefaultAsync(t => t.TaskId == id, ct);
        if (task is null) return NotFound();
        if (task.TaskType != TaskType.Video)
            throw new UnprocessableException("task_not_video", "Task này không phải task Video.");

        var duplicate = request.Videos.GroupBy(v => v.SourceVideoId).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
            throw new UnprocessableException("video_duplicate", $"Video #{duplicate.Key} bị chọn nhiều lần.");

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        task = await db.WorkTasks
            .FromSqlInterpolated($"SELECT * FROM task WHERE task_id = {id} FOR UPDATE")
            .SingleAsync(ct);
        var now = clock.GetUtcNow();
        var requested = request.Videos.ToDictionary(v => v.SourceVideoId);
        var current = await db.TaskVideos
            .Where(tv => tv.TaskId == id && tv.Status != TaskVideoStatus.Reassigned &&
                tv.Status != TaskVideoStatus.Cancelled)
            .ToListAsync(ct);
        var currentById = current.ToDictionary(tv => tv.SourceVideoId);
        var reviewers = new Dictionary<long, AppUser>();

        foreach (var item in request.Videos)
        {
            var transcriptReviewerId = item.TranscriptReviewerUserId ?? item.ReviewerUserId;
            var labelsReviewerId = item.LabelsReviewerUserId ?? transcriptReviewerId;

            if (transcriptReviewerId.HasValue)
            {
                foreach (var reviewerId in new[] { transcriptReviewerId.Value, labelsReviewerId!.Value }.Distinct())
                {
                    if (!reviewers.ContainsKey(reviewerId))
                    {
                        var reviewer = await db.AppUsers.Include(u => u.Role)
                            .SingleOrDefaultAsync(u => u.UserId == reviewerId, ct);
                        if (reviewer is null || reviewer.Status != UserStatus.Active ||
                            reviewer.Role.RoleName != RoleName.Reviewer)
                            throw new UnprocessableException("reviewer_invalid", "Reviewer không tồn tại, không hoạt động hoặc sai vai.");
                        reviewers.Add(reviewerId, reviewer);
                    }
                }
            }

            var lockedVideos = await db.SourceVideos
                .FromSqlInterpolated(
                    $"SELECT * FROM source_video WHERE source_video_id = {item.SourceVideoId} FOR UPDATE")
                .ToListAsync(ct);
            var video = lockedVideos.FirstOrDefault();
            if (video is null)
                throw new UnprocessableException("video_not_found", $"Không tìm thấy video #{item.SourceVideoId}.");
            if (await db.TaskVideos.AnyAsync(tv => tv.SourceVideoId == item.SourceVideoId &&
                tv.TaskId != id && tv.Status != TaskVideoStatus.Reviewed &&
                tv.Status != TaskVideoStatus.Reassigned && tv.Status != TaskVideoStatus.Cancelled, ct))
                throw new UnprocessableException("video_already_assigned", $"Video #{item.SourceVideoId} đã thuộc task Video đang hoạt động.");

            var existing = currentById.GetValueOrDefault(item.SourceVideoId);
            if (existing is null && video.Status != SourceVideoStatus.ReadyForTranscriptReview)
                throw new UnprocessableException("video_stage_unavailable", $"Video #{item.SourceVideoId} chưa sẵn sàng cho bước transcript.");
            if (video.ClaimedBy is not null &&
                (video.TranscriptAssignedTo != transcriptReviewerId || video.LabelsAssignedTo != labelsReviewerId))
                throw new ConflictException("source_video_claim_active", $"Video #{item.SourceVideoId} đang được Reviewer giữ.");

            if (existing?.Status == TaskVideoStatus.Reviewed)
                continue;

            if (transcriptReviewerId.HasValue)
            {
                video.TranscriptAssignedTo = transcriptReviewerId;
                video.LabelsAssignedTo = labelsReviewerId;
            }
            else
            {
                if (existing is not null && video.TranscriptAssignedTo == existing.TranscriptReviewerUserId)
                    video.TranscriptAssignedTo = null;
                if (existing is not null && video.LabelsAssignedTo == existing.LabelsReviewerUserId)
                    video.LabelsAssignedTo = null;
            }
            video.UpdatedAt = now;
            if (existing is null)
                db.TaskVideos.Add(new TaskVideo
                {
                    TaskId = id,
                    SourceVideoId = item.SourceVideoId,
                    TranscriptReviewerUserId = transcriptReviewerId,
                    LabelsReviewerUserId = labelsReviewerId,
                    Status = TaskVideoStatus.Queued,
                    IncludedAt = now
                });
            else
            {
                existing.TranscriptReviewerUserId = transcriptReviewerId;
                existing.LabelsReviewerUserId = labelsReviewerId;
            }
        }

        foreach (var row in current.Where(tv => !requested.ContainsKey(tv.SourceVideoId) &&
                     tv.Status != TaskVideoStatus.Reviewed))
        {
            var video = await db.SourceVideos
                .FromSqlInterpolated(
                    $"SELECT * FROM source_video WHERE source_video_id = {row.SourceVideoId} FOR UPDATE")
                .SingleAsync(ct);
            if (video.ClaimedBy is not null)
                throw new ConflictException("source_video_claim_active", $"Video #{row.SourceVideoId} đang được Reviewer giữ.");

            row.Status = TaskVideoStatus.Reassigned;
            if (video.TranscriptAssignedTo == row.TranscriptReviewerUserId) video.TranscriptAssignedTo = null;
            if (video.LabelsAssignedTo == row.LabelsReviewerUserId) video.LabelsAssignedTo = null;
        }

        var completedNotIncluded = current.Count(tv =>
            tv.Status == TaskVideoStatus.Reviewed && !requested.ContainsKey(tv.SourceVideoId));
        var targetQty = request.Videos.Count + completedNotIncluded;
        if (targetQty > 0) task.TargetQty = targetQty;
        task.Status = current.Count(tv => tv.Status == TaskVideoStatus.Reviewed) >= task.TargetQty
            ? WorkTaskStatus.Completed
            : WorkTaskStatus.InProgress;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return await GetTaskVideos(id, ct);
    }

    /// <summary>Danh sách người có thể giao việc theo loại task.</summary>
    /// <remarks>Chỉ trả người đang hoạt động và đúng vai: task thu âm là Speaker, task duyệt là Reviewer.</remarks>
    [HttpGet("assignable-users")]
    [ProducesResponseType(typeof(IReadOnlyList<AssignableUserDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<AssignableUserDto>>> AssignableUsers(
        [FromQuery, BindRequired] TaskType taskType, CancellationToken ct)
        => Ok(await taskService.GetAssignableUsersAsync(taskType, ct));

    /// <summary>Tổng hợp theo từng người đang nhận việc.</summary>
    /// <remarks>
    /// Mỗi người: số task đang làm, tổng chỉ tiêu, tổng đã xong, phần trăm, số task quá hạn.
    /// Dùng để Task Manager thấy ai đang quá tải hay chậm trước khi giao thêm.
    /// </remarks>
    [HttpGet("by-assignee")]
    [ProducesResponseType(typeof(IReadOnlyList<AssigneeSummaryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<AssigneeSummaryDto>>> ByAssignee(CancellationToken ct)
        => Ok(await taskService.GetAssigneeSummaryAsync(ct));

    /// <summary>Tổng quan trang chủ Task Manager: đợt phụ trách, tải từng người, task còn chạy.</summary>
    /// <remarks>
    /// Dùng cho dashboard của Task Manager/Admin: danh sách đợt phụ trách, khối lượng của từng người
    /// và số task còn chạy. Trả 403 nếu không phải Task Manager/Admin.
    /// </remarks>
    [HttpGet("/api/task-manager/overview")]
    [ProducesResponseType(typeof(TaskManagerOverviewDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<TaskManagerOverviewDto>> Overview(CancellationToken ct)
        => Ok(await taskService.GetManagerOverviewAsync(User.GetUserId(), User.IsInRole("Admin"), ct));
}
