using CodeSwitchLabel.Api.Infrastructure;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Dtos;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace CodeSwitchLabel.Api.Controllers;

/// <summary>
/// Đợt thu thập do Task Manager lập kế hoạch (thường kéo dài 1-2 tuần / tháng).
/// Task có thể độc lập (wave_id NULL) rồi gắn vào đợt sau; xoá task khỏi
/// đợt là xoá vĩnh viễn task đó.
/// </summary>
/// <remarks>
/// Chỉ tiêu và thời gian của đợt ràng buộc với các task con, phần lớn do trigger của
/// database chặn: tổng chỉ tiêu task không được vượt chỉ tiêu đợt, hạn task phải nằm
/// trong khoảng ngày của đợt, và không được hạ chỉ tiêu xuống dưới phần đã chia.
/// Chỉ Task Manager phụ trách đợt và Admin được sửa/xoá.
/// </remarks>
[ApiController]
[Route("api/waves")]
[Tags(ApiTags.Waves)]
[Authorize(Roles = "TaskManager,Admin")]
public class WavesController(IWaveService waveService, IScriptService scriptService) : ControllerBase
{
    /// <summary>Danh sách Wave cho trang Kho câu theo đợt.</summary>
    [HttpGet("/api/admin/recording-batches")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(PagedResult<WaveListItemDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<WaveListItemDto>>> RecordingBatches(
        [FromQuery] WaveSearchRequest request, CancellationToken ct)
        => Ok(await waveService.SearchAsync(request, User.GetUserId(), RoleName.Admin, ct));

    /// <summary>Chi tiết Wave trong kho câu theo đợt.</summary>
    [HttpGet("/api/admin/recording-batches/{id:long}")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(WaveDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<WaveDto>> RecordingBatch(long id, CancellationToken ct)
        => Ok(await waveService.GetAsync(id, User.GetUserId(), true, ct));

    /// <summary>Tạo Wave mới từ các script còn sẵn sàng ở Wave đã xong và batch nhập đã duyệt.</summary>
    /// <remarks>
    /// Chọn ít nhất hai nguồn tổng cộng trong `waveIds`, `batchIds` và `freeBatchIds`. Chỉ câu đã duyệt,
    /// chưa ghi âm, chưa bị giữ trong task và chưa thuộc Free Batch khác được chuyển sang Wave mới.
    /// Chủ đề phải khớp; số câu được chuyển không vượt `targetQty + bufferQty`.
    /// </remarks>
    [HttpPost("/api/admin/recording-batches/merge")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(WaveDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<WaveDto>> MergeRecordingBatches(
        [FromBody] MergeWavesRequest request, CancellationToken ct)
    {
        var wave = await waveService.MergeAsync(request, User.GetUserId(), ct);
        return CreatedAtAction(nameof(Get), new { id = wave.WaveId }, wave);
    }

    /// <summary>Bổ sung script đang rảnh cùng chủ đề cho tới chỉ tiêu cộng buffer của Wave.</summary>
    [HttpPost("/api/admin/recording-batches/{id:long}/fill")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(WaveScriptFillResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<WaveScriptFillResultDto>> FillRecordingBatch(
        long id, CancellationToken ct)
        => Ok(await waveService.FillAvailableScriptsAsync(id, ct));

    /// <summary>Bổ sung script từ các Free Batch đã chọn vào Wave còn thiếu câu.</summary>
    [HttpPost("/api/admin/recording-batches/{id:long}/fill-from-free-batches")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(WaveScriptFillResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<WaveScriptFillResultDto>> FillRecordingBatchFromFreeBatches(
        long id, [FromBody] FillWaveScriptsRequest request, CancellationToken ct)
        => Ok(await waveService.FillAvailableScriptsFromFreeBatchesAsync(id, request, ct));

    /// <summary>Danh sách script thuộc Wave, có trạng thái và lịch sử.</summary>
    [HttpGet("/api/admin/recording-batches/{id:long}/scripts")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(PagedResult<ImportBatchScriptDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PagedResult<ImportBatchScriptDto>>> RecordingBatchScripts(
        long id, [FromQuery] PageRequest request, CancellationToken ct)
        => Ok(await scriptService.GetWaveScriptsAsync(id, request, ct));

    /// <summary>Tạo đợt mới — CHỈ Admin. Ở trạng thái Open (chưa có nhiệm vụ nào).
    /// Chỉ tiêu từ 2000 đến 5000 cặp câu.</summary>
    /// <remarks>
    /// **Chỉ Admin tạo được đợt.** Trước đây Task Manager cũng tạo được và **tự gán đợt cho
    /// chính mình**, tức đi vòng qua Admin — không khớp luồng nghiệp vụ, nơi Admin giao việc
    /// xuống cho Task Manager rồi Task Manager mới chia task cho Speaker và Reviewer.
    ///
    /// Giao luôn cho Task Manager bằng `assignedToUserId` ngay trong lần gọi này: "tạo nhiệm vụ
    /// CHO manager" là một hành động, không phải hai. Bỏ trống thì đợt nằm im và **không Task
    /// Manager nào nhìn thấy** cho tới khi gọi `POST /api/waves/{id}/assign`.
    ///
    /// Trả 422 nếu chỉ tiêu ngoài khoảng 2000–5000, ngày không hợp lệ, hoặc
    /// `assigned_to_invalid_role` khi người được chọn không giữ vai Task Manager.
    /// </remarks>
    [HttpPost]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(WaveDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<WaveDto>> Create(
        [FromBody] CreateWaveRequest request, CancellationToken ct)
    {
        var created = await waveService.CreateAsync(request, User.GetUserId(), ct);
        return CreatedAtAction(nameof(Get), new { id = created.WaveId }, created);
    }

    /// <summary>Danh sách đợt, lọc theo trạng thái, có phân trang.</summary>
    /// <remarks>
    /// Mỗi dòng kèm tiến độ: tổng chỉ tiêu đã chia cho các task, số task và số task đã xong.
    /// Task Manager chỉ xem được đợt được giao cho mình (read-only).
    ///
    /// `?sort=` nhận `waveId`, `startDate`, `endDate`, `status`, `createdAt`;
    /// `?dir=asc|desc` (mặc định `asc`). Bỏ trống `sort` thì ra đợt mới nhất trước.
    /// </remarks>
    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<WaveListItemDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<WaveListItemDto>>> Search(
        [FromQuery] WaveSearchRequest request, CancellationToken ct)
    {
        var userId = User.GetUserId();
        var roleClaim = User.FindFirst(ClaimTypes.Role)?.Value;
        RoleName? userRole = null;
        if (roleClaim != null && Enum.TryParse<RoleName>(roleClaim.Replace("_", ""), true, out var r))
        {
            userRole = r;
        }

        return Ok(await waveService.SearchAsync(request, userId, userRole, ct));
    }

    /// <summary>Đếm script đã duyệt, chưa thuộc wave, chưa được giữ trong task chưa huỷ và chưa có recording chờ duyệt/đạt.</summary>
    /// <remarks>
    /// Dùng để Task Manager biết còn đủ câu nào để lập đợt mới. `domain` là mã chủ đề, bắt buộc.
    /// Trả 404 nếu chủ đề không tồn tại.
    /// </remarks>
    [HttpGet("available-scripts")]
    [ProducesResponseType(typeof(AvailableScriptCountDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AvailableScriptCountDto>> GetAvailableScriptCount(
        [FromQuery, Required] string domain, CancellationToken ct)
        => Ok(await waveService.GetAvailableScriptCountAsync(domain, ct));

    /// <summary>
    /// Lấy task thu âm duy nhất của đợt; nếu chưa có thì tạo mới với chỉ tiêu bằng cả đợt.
    /// </summary>
    /// <remarks>
    /// Idempotent: gọi lại nhiều lần vẫn trả về đúng một task thu âm. Chỉ tiêu của task bằng
    /// `targetQty` của đợt, hạn là cuối ngày `endDate` theo giờ Việt Nam.
    ///
    /// `autoFill=true` (mặc định) tự lấp các cặp câu đã duyệt nội dung cho tới khi đủ chỉ tiêu
    /// hoặc hết câu phù hợp; `autoFill=false` chỉ tạo task rỗng để Task Manager tự thêm mục.
    /// </remarks>
    [HttpPost("{id:long}/recording-task")]
    [ProducesResponseType(typeof(TaskDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<TaskDetailDto>> GetOrCreateRecordingTask(
        long id, [FromQuery] bool autoFill = true, CancellationToken ct = default)
        => Ok(await waveService.GetOrCreateRecordingTaskAsync(
            id, autoFill, User.GetUserId(), User.IsInRole("Admin"), ct));

    /// <summary>Chi tiết một đợt.</summary>
    /// <remarks>
    /// Trả thông tin đợt kèm tiến độ: tổng chỉ tiêu đã chia, số task, số task đã xong.
    /// Task Manager chỉ xem được đợt được giao cho mình. Trả 404 nếu đợt không tồn tại.
    /// </remarks>
    [HttpGet("{id:long}")]
    [ProducesResponseType(typeof(WaveDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<WaveDto>> Get(long id, CancellationToken ct)
        => Ok(await waveService.GetAsync(id, User.GetUserId(), User.IsInRole("Admin"), ct));

    /// <summary>Dashboard chiến dịch: quy mô câu, thời lượng audio và nhân khẩu Speaker.</summary>
    /// <remarks>
    /// Thống kê tổng quan cho màn hình quản lý đợt: số câu, tổng thời lượng audio, số người đọc tham gia.
    /// Trả 404 nếu đợt không tồn tại.
    /// </remarks>
    [HttpGet("{id:long}/dashboard")]
    [ProducesResponseType(typeof(WaveDashboardDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<WaveDashboardDto>> Dashboard(long id, CancellationToken ct)
        => Ok(await waveService.GetDashboardAsync(id, User.GetUserId(), User.IsInRole("Admin"), ct));

    // TaskManager phụ trách đợt và Admin đều sửa được
    /// <summary>Sửa tên, chủ đề, chỉ tiêu hoặc khoảng ngày. Trường nào để trống thì giữ nguyên.</summary>
    /// <remarks>
    /// Không hạ chỉ tiêu xuống dưới phần đã chia cho các task — database sẽ từ chối.
    ///
    /// body **không còn nhận `status`**. Trạng thái đợt là hàm của các nhiệm vụ bên
    /// trong (chưa có nhiệm vụ nào → `Open`, có nhiệm vụ → `InProgress`, mọi nhiệm vụ đều
    /// `Completed` → `Completed`) và được tính lại mỗi khi nhiệm vụ đổi, nên không có
    /// đường nào để bấm tay đặt nó.
    /// </remarks>
    [HttpPatch("{id:long}")]
    [ProducesResponseType(typeof(WaveDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<WaveDto>> Update(
        long id, [FromBody] UpdateWaveRequest request, CancellationToken ct)
        => Ok(await waveService.UpdateAsync(id, request, User.GetUserId(), User.IsInRole("Admin"), ct));

    // Xoá đợt — các task con tự động thành task độc lập nhờ ON DELETE SET NULL
    /// <summary>Xoá đợt. Task đang gắn tự động thành task độc lập (wave_id = null).</summary>
    /// <remarks>
    /// Chỉ Admin được gọi. Task trong đợt không bị xoá, chỉ chuyển thành task độc lập (wave_id = null).
    /// Trả 404 nếu đợt không tồn tại, 403 nếu không phải Admin.
    /// </remarks>
    [HttpDelete("{id:long}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        await waveService.DeleteAsync(id, User.GetUserId(), User.IsInRole("Admin"), ct);
        return NoContent();
    }

    /// <summary>Xoá vĩnh viễn một task khỏi đợt.</summary>
    /// <remarks>
    /// Task biến mất khỏi đợt, trang Speaker/Reviewer và API chi tiết task. Lượt giao, mục công việc,
    /// hàng đợi và liên kết task_recording xoá theo task; bản ghi thu âm và lượt duyệt được giữ lại
    /// với task_id NULL. Xoá được cả task đã hoàn thành hoặc đã có dữ liệu nộp.
    /// </remarks>
    [HttpDelete("{id:long}/tasks/{taskId:long}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeleteTask(long id, long taskId, CancellationToken ct)
    {
        await waveService.DeleteTaskAsync(id, taskId, User.GetUserId(), User.IsInRole("Admin"), ct);
        return NoContent();
    }

    /// <summary>Giao hoặc lấy lại đợt cho Task Manager. Chỉ Admin.</summary>
    /// <remarks>
    /// Truyền assignedToUserId = null để lấy lại (unassign). User phải có role task_manager.
    /// Database trigger sẽ chặn nếu gán cho role khác.
    /// </remarks>
    [HttpPost("{id:long}/assign")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(WaveDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<WaveDto>> Assign(
        long id, [FromBody] AssignWaveRequest request, CancellationToken ct)
        => Ok(await waveService.AssignAsync(id, request.AssignedToUserId, ct));
}

public record AssignWaveRequest
{
    public long? AssignedToUserId { get; init; }
}
