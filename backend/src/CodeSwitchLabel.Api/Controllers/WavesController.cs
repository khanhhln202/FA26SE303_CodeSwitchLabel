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
/// Chỉ tiêu thuộc từng task. Các trường chỉ tiêu Wave cũ được giữ cho tương thích API nhưng không còn được dùng.
/// Chỉ Task Manager phụ trách đợt và Admin được sửa/xoá.
/// </remarks>
[ApiController]
[Route("api/waves")]
[Tags(ApiTags.Waves)]
[Authorize(Roles = "TaskManager,Admin")]
public class WavesController(
    IWaveService waveService, IScriptService scriptService, IScriptImportJobService importJobs) : ControllerBase
{
    /// <summary>Tạo đợt mới và xếp file câu vào đợt để import nền.</summary>
    /// <remarks>
    /// Gửi multipart/form-data: waveName, domain, file; targetQty cũ được nhận nhưng bỏ qua. Có thể kèm bufferQty,
    /// assignedToUserId và batchName. File nhận .json hoặc .txt (tối đa 20 MB).
    /// Trả 202 cùng Wave và import job vừa tạo.
    /// </remarks>
    [HttpPost("import")]
    [Authorize(Roles = "Admin,TaskManager")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(20 * 1024 * 1024)]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> CreateAndImport(
        [FromForm] CreateWaveImportForm form, CancellationToken ct)
    {
        var file = form.File!;
        var fileName = string.IsNullOrWhiteSpace(file.FileName) ? "import.json" : file.FileName;
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (ext is not (".json" or ".txt" or ""))
            return UnprocessableEntity(new ProblemDetails
            {
                Status = StatusCodes.Status422UnprocessableEntity,
                Title = $"File {fileName} không phải JSON hoặc TXT."
            });
        if (file.Length == 0)
            return UnprocessableEntity(new ProblemDetails
            {
                Status = StatusCodes.Status422UnprocessableEntity,
                Title = "File rỗng, không có gì để nhập."
            });
        if (ext == ".txt" && string.IsNullOrWhiteSpace(form.Domain))
            return UnprocessableEntity(new ProblemDetails
            {
                Status = StatusCodes.Status422UnprocessableEntity,
                Title = "File .txt cần chọn chủ đề đang hoạt động."
            });

        var wave = await waveService.CreateAsync(new CreateWaveRequest
        {
            WaveName = form.WaveName,
            Domain = form.Domain,
            TargetQty = form.TargetQty,
            BufferQty = form.BufferQty,
            AssignedToUserId = User.IsInRole("Admin") ? form.AssignedToUserId : User.GetUserId()
        }, User.GetUserId(), ct);

        try
        {
            await using var stream = file.OpenReadStream();
            var job = await importJobs.EnqueueAsync(stream, fileName, User.GetUserId(), form.BatchName,
                form.Domain, wave.WaveId, form.BufferQty, ct);
            return Accepted(new { wave, importJob = job });
        }
        catch
        {
            await waveService.DeleteAsync(wave.WaveId, User.GetUserId(), true, CancellationToken.None);
            throw;
        }
    }

    /// <summary>Danh sách Wave cho trang Kho câu theo đợt.</summary>
    /// <remarks>Admin có thể phân trang, sắp xếp và lọc các đợt theo trạng thái.</remarks>
    [HttpGet("/api/admin/recording-batches")]
    [Tags(ApiTags.RecordingBatches)]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(PagedResult<WaveListItemDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<WaveListItemDto>>> RecordingBatches(
        [FromQuery] WaveSearchRequest request, CancellationToken ct)
        => Ok(await waveService.SearchAsync(request, User.GetUserId(), RoleName.Admin, ct));

    /// <summary>Chi tiết Wave trong kho câu theo đợt.</summary>
    /// <remarks>Admin truyền mã đợt để xem thông tin đợt, người phụ trách và trạng thái tính theo tiến độ các task. Trả 404 nếu đợt không tồn tại.</remarks>
    [HttpGet("/api/admin/recording-batches/{id:long}")]
    [Tags(ApiTags.RecordingBatches)]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(WaveDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<WaveDto>> RecordingBatch(long id, CancellationToken ct)
        => Ok(await waveService.GetAsync(id, User.GetUserId(), true, ct));

    /// <summary>Tạo Wave mới từ các nguồn đã chọn, chuyển câu sẵn sàng và task của các Wave nguồn.</summary>
    /// <remarks>
    /// Chọn ít nhất hai nguồn tổng cộng từ `waveIds`, `batchIds`, `freeBatchIds` và kho tự do cùng chủ đề.
    /// Dùng `includeDomainPool: true` để tính kho tự do là một nguồn. Chỉ câu đã duyệt,
    /// chưa ghi âm, chưa bị giữ trong task và chưa thuộc Free Batch khác được chuyển sang Wave mới.
    /// Chủ đề phải khớp. Nguồn không có câu sẵn sàng vẫn được gộp; task của Wave nguồn chuyển sang Wave mới.
    /// </remarks>
    [HttpPost("/api/admin/recording-batches/merge")]
    [Tags(ApiTags.RecordingBatches)]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(WaveDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<WaveDto>> MergeRecordingBatches(
        [FromBody] MergeWavesRequest request, CancellationToken ct)
    {
        var wave = await waveService.MergeAsync(request, User.GetUserId(), ct);
        return CreatedAtAction(nameof(Get), new { id = wave.WaveId }, wave);
    }

    /// <summary>Bổ sung câu sẵn sàng cùng chủ đề vào đợt.</summary>
    /// <remarks>Admin có thể đặt số câu tối đa bằng `count`. Khi bỏ trống, hệ thống lấy mọi câu đủ điều kiện trong kho chung. Phản hồi cho biết số câu đã thêm và tổng số câu trong đợt.</remarks>
    [HttpPost("/api/admin/recording-batches/{id:long}/fill")]
    [Tags(ApiTags.RecordingBatches)]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(WaveScriptFillResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<WaveScriptFillResultDto>> FillRecordingBatch(
        long id, [FromQuery, Range(1, 10_000)] int? count, CancellationToken ct)
        => Ok(await waveService.FillAvailableScriptsAsync(id, ct, count));

    /// <summary>Chuyển câu từ các Free Batch đã chọn vào đợt.</summary>
    /// <remarks>Admin gửi `freeBatchIds`. Các câu đủ điều kiện cùng chủ đề chuyển vào đợt và được gỡ khỏi Free Batch. Đợt đã hoàn thành trả 422.</remarks>
    [HttpPost("/api/admin/recording-batches/{id:long}/fill-from-free-batches")]
    [Tags(ApiTags.RecordingBatches)]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(WaveScriptFillResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<WaveScriptFillResultDto>> FillRecordingBatchFromFreeBatches(
        long id, [FromBody] FillWaveScriptsRequest request, CancellationToken ct)
        => Ok(await waveService.FillAvailableScriptsFromFreeBatchesAsync(id, request, ct));

    /// <summary>Danh sách script thuộc Wave, có trạng thái và lịch sử.</summary>
    /// <remarks>Admin truyền mã đợt để tra cứu các cặp câu và lịch sử xử lý theo trang, kể cả câu hiện chưa sẵn sàng giao.</remarks>
    [HttpGet("/api/admin/recording-batches/{id:long}/scripts")]
    [Tags(ApiTags.RecordingBatches)]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(PagedResult<ImportBatchScriptDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PagedResult<ImportBatchScriptDto>>> RecordingBatchScripts(
        long id, [FromQuery] PageRequest request, CancellationToken ct)
        => Ok(await scriptService.GetWaveScriptsAsync(id, request, ct));

    /// <summary>Tạo đợt mới cho Task Manager hiện tại hoặc giao một đợt cho Manager (Admin).</summary>
    /// <remarks>
    /// Task Manager tạo đợt của mình; `assignedToUserId` chỉ có tác dụng với Admin.
    ///
    /// Request cũ có thể gửi targetQty nhưng trường này bị bỏ qua. Trả `assigned_to_invalid_role`
    /// khi người được chọn không giữ vai Task Manager.
    /// </remarks>
    [HttpPost]
    [Authorize(Roles = "Admin,TaskManager")]
    [ProducesResponseType(typeof(WaveDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<WaveDto>> Create(
        [FromBody] CreateWaveRequest request, CancellationToken ct)
    {
        var assignedTo = User.IsInRole("Admin") ? request.AssignedToUserId : User.GetUserId();
        var created = await waveService.CreateAsync(request with { AssignedToUserId = assignedTo }, User.GetUserId(), ct);
        return CreatedAtAction(nameof(Get), new { id = created.WaveId }, created);
    }

    /// <summary>Tạo đợt từ kho câu tự do của một chủ đề.</summary>
    /// <remarks>Hệ thống chuyển các câu sẵn sàng của chủ đề vào đợt mới. `count` là số câu yêu cầu. Bỏ trống để lấy toàn bộ câu đủ điều kiện. Nếu không đủ câu, trả 422. Đợt do Task Manager tạo được giao cho chính người tạo.</remarks>
    [HttpPost("from-domain-pool")]
    [ProducesResponseType(typeof(WaveDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<WaveDto>> CreateFromDomainPool(CreateWaveFromDomainPoolRequest request, CancellationToken ct)
    {
        var userId = User.GetUserId();
        var created = await waveService.CreateFromDomainPoolAsync(
            User.IsInRole("Admin") ? request : request with { AssignedToUserId = userId }, userId, ct);
        return CreatedAtAction(nameof(Get), new { id = created.WaveId }, created);
    }

    /// <summary>Gộp từ hai nguồn cùng chủ đề trở lên thành một đợt mới.</summary>
    /// <remarks>Admin có thể chọn các đợt, batch nhập và Free Batch. Task Manager có thể chọn các đợt mình phụ trách. Dùng <c>includeDomainPool: true</c> để tính kho tự do cùng chủ đề là một nguồn và chuyển toàn bộ câu sẵn sàng từ kho đó. Hệ thống chuyển các câu đủ điều kiện và các task của đợt nguồn vào đợt mới.</remarks>
    [HttpPost("merge")]
    [ProducesResponseType(typeof(WaveDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<WaveDto>> Merge(MergeWavesRequest request, CancellationToken ct)
    {
        var created = await waveService.MergeAsync(request, User.GetUserId(), ct, User.IsInRole("Admin"));
        return CreatedAtAction(nameof(Get), new { id = created.WaveId }, created);
    }

    /// <summary>Danh sách đợt, lọc theo trạng thái, có phân trang.</summary>
    /// <remarks>
    /// Mỗi dòng kèm tiến độ: tổng chỉ tiêu đã chia cho các task, số task và số task đã xong.
    /// Task Manager chỉ xem được đợt thuộc mình; Admin xem được tất cả.
    ///
    /// `?sort=` nhận `waveId`, `status`, `createdAt`;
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
    /// Lấy task thu âm duy nhất của đợt; nếu chưa có thì tạo mới theo chỉ tiêu riêng trong request.
    /// </summary>
    /// <remarks>
    /// Idempotent: gọi lại nhiều lần vẫn trả về đúng một task thu âm. Khi chưa có task,
    /// body cần `targetQty`, `startDate` và `deadline` riêng cho task.
    ///
    /// `autoFill=true` (mặc định) tự lấp các cặp câu đã duyệt nội dung cho tới khi đủ chỉ tiêu task
    /// hoặc hết câu phù hợp; `autoFill=false` chỉ tạo task rỗng để Task Manager tự thêm mục.
    /// </remarks>
    [HttpPost("{id:long}/recording-task")]
    [ProducesResponseType(typeof(TaskDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<TaskDetailDto>> GetOrCreateRecordingTask(
        long id, [FromBody] CreateRecordingTaskRequest request,
        [FromQuery] bool autoFill = true, CancellationToken ct = default)
        => Ok(await waveService.GetOrCreateRecordingTaskAsync(
            id, request, autoFill, User.GetUserId(), User.IsInRole("Admin"), ct));

    /// <summary>Chi tiết một đợt.</summary>
    /// <remarks>
    /// Trả thông tin đợt kèm thống kê task; các trường chỉ tiêu Wave cũ vẫn có để tương thích API.
    /// Task Manager chỉ xem được đợt được giao cho mình. Trả 404 nếu đợt không tồn tại.
    /// </remarks>
    [HttpGet("{id:long}")]
    [ProducesResponseType(typeof(WaveDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<WaveDto>> Get(long id, CancellationToken ct)
        => Ok(await waveService.GetAsync(id, User.GetUserId(), User.IsInRole("Admin"), ct));

    /// <summary>Liệt kê cặp câu và lịch sử xử lý trong một đợt.</summary>
    /// <remarks>Trả danh sách có phân trang, kèm trạng thái kho của từng câu. Admin xem được mọi đợt. Task Manager chỉ xem được đợt được giao cho mình.</remarks>
    [HttpGet("{id:long}/scripts")]
    [ProducesResponseType(typeof(PagedResult<ImportBatchScriptDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<ImportBatchScriptDto>>> WaveScripts(
        long id, [FromQuery] PageRequest page, CancellationToken ct)
    {
        await waveService.GetAsync(id, User.GetUserId(), User.IsInRole("Admin"), ct);
        return Ok(await scriptService.GetWaveScriptsAsync(id, page, ct));
    }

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
    /// <summary>Sửa tên hoặc chủ đề. targetQty cũ được nhận nhưng bỏ qua.</summary>
    /// <remarks>
    /// Wave không có chỉ tiêu; targetQty cũ được nhận nhưng bỏ qua.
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

public sealed class CreateWaveImportForm
{
    [Required, StringLength(255, MinimumLength = 1)]
    public string WaveName { get; init; } = string.Empty;

    [Required]
    public string? Domain { get; init; }

    // Legacy request field accepted for compatibility and ignored.
    public int? TargetQty { get; init; }

    [Range(0, 10_000)]
    public int? BufferQty { get; init; }

    [Range(1, long.MaxValue)]
    public long? AssignedToUserId { get; init; }

    [Required]
    public IFormFile? File { get; init; }

    [StringLength(200)]
    public string? BatchName { get; init; }
}
