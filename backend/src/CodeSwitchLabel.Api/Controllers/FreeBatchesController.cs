using CodeSwitchLabel.Api.Infrastructure;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeSwitchLabel.Api.Controllers;

/// <summary>Quản lý Free Batch — câu đã duyệt, chưa ghi âm và chưa thuộc task ghi âm chạy.</summary>
/// <remarks>Chỉ Task Manager và Admin được gọi. Free Batch dùng để Task Manager chia lô câu cho Speaker tự chọn.</remarks>
[ApiController]
[Route("api/free-batches")]
[Tags(ApiTags.RecordingBatches)]
[Authorize(Roles = "TaskManager,Admin")]
public class FreeBatchesController(IFreeBatchService freeBatches) : ControllerBase
{
    /// <summary>Danh sách Free Batch và số câu hiện còn sẵn sàng giao.</summary>
    /// <remarks>Task Manager và Admin có thể lọc theo trạng thái và phân trang.</remarks>
    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<FreeBatchDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<FreeBatchDto>>> List(
        [FromQuery] PageRequest request,
        [FromQuery] string? status,
        CancellationToken ct)
        => Ok(await freeBatches.SearchAsync(request, status, ct));

    /// <summary>Câu Speaker đóng góp ngoài task, đã được duyệt và còn sẵn sàng theo chủ đề.</summary>
    /// <remarks>Task Manager và Admin dùng để xem câu có thể giao ghi âm. Có lọc theo chủ đề và phân trang.</remarks>
    [HttpGet("contribution-pool")]
    [ProducesResponseType(typeof(PagedResult<FreeBatchScriptDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<FreeBatchScriptDto>>> ContributionPool(
        [FromQuery] ContributionPoolQuery query, CancellationToken ct)
        => Ok(await freeBatches.GetContributionPoolAsync(query, ct));

    /// <summary>Liệt kê kho câu tự do theo từng chủ đề.</summary>
    /// <remarks>Mỗi chủ đề đang hoạt động có số câu sẵn sàng, đã vào task, đã có bản ghi, đang bị khóa, chờ duyệt hoặc có nguồn Free Batch.</remarks>
    [HttpGet("domain-pools")]
    [ProducesResponseType(typeof(IReadOnlyList<DomainPoolDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<DomainPoolDto>>> DomainPools(CancellationToken ct)
        => Ok(await freeBatches.GetDomainPoolsAsync(ct));

    /// <summary>Danh sách câu trong kho tự do của một Domain.</summary>
    /// <remarks>Truyền mã chủ đề để xem câu có phân trang. Mỗi câu có nội dung cs/vi, nguồn và cờ cho biết câu sẵn sàng giao hoặc đang chờ duyệt.</remarks>
    [HttpGet("domain-pools/{domain}/scripts")]
    [ProducesResponseType(typeof(PagedResult<FreeBatchScriptDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<FreeBatchScriptDto>>> DomainPoolScripts(
        string domain, [FromQuery] PageRequest request, CancellationToken ct)
        => Ok(await freeBatches.GetDomainPoolScriptsAsync(domain, request, ct));

    /// <summary>Danh sách kho câu theo từng Task đóng góp.</summary>
    /// <remarks>Trả tổng số câu và số câu theo từng trạng thái sử dụng. Task Manager thấy các task mình tạo hoặc phụ trách. Admin thấy toàn bộ.</remarks>
    [HttpGet("task-pools")]
    [ProducesResponseType(typeof(IReadOnlyList<TaskPoolDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<TaskPoolDto>>> TaskPools(CancellationToken ct)
        => Ok(await freeBatches.GetTaskPoolsAsync(User.GetUserId(), User.IsInRole("Admin"), ct));

    /// <summary>Danh sách câu thuộc kho của một Task đóng góp.</summary>
    /// <remarks>Trả nội dung cs/vi và trạng thái sẵn sàng giao của từng câu, có phân trang. Trả 404 nếu task đóng góp không tồn tại hoặc nằm ngoài phạm vi của người gọi.</remarks>
    [HttpGet("task-pools/{taskId:long}/scripts")]
    [ProducesResponseType(typeof(PagedResult<FreeBatchScriptDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PagedResult<FreeBatchScriptDto>>> TaskPoolScripts(
        long taskId, [FromQuery] PageRequest request, CancellationToken ct)
        => Ok(await freeBatches.GetTaskPoolScriptsAsync(taskId, request, User.GetUserId(), User.IsInRole("Admin"), ct));

    /// <summary>Chi tiết câu trong Free Batch, giữ mã và nguồn gốc của từng script.</summary>
    /// <remarks>Trả chi tiết lô và trạng thái sẵn sàng của các câu. Trả 404 nếu Free Batch không tồn tại.</remarks>
    [HttpGet("{id:long}")]
    [ProducesResponseType(typeof(FreeBatchDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<FreeBatchDto>> Get(long id, CancellationToken ct)
        => Ok(await freeBatches.GetAsync(id, ct));

    /// <summary>Câu trong Free Batch, có phân trang.</summary>
    /// <remarks>Truyền mã Free Batch để xem nội dung cs/vi, nguồn và trạng thái sẵn sàng của từng câu trong lô.</remarks>
    [HttpGet("{id:long}/scripts")]
    [ProducesResponseType(typeof(PagedResult<FreeBatchScriptDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PagedResult<FreeBatchScriptDto>>> GetScripts(
        long id, [FromQuery] PageRequest request, CancellationToken ct)
        => Ok(await freeBatches.GetScriptsAsync(id, request, ct));

    /// <summary>Tạo Free Batch từ các câu đã duyệt, chưa ghi âm và chưa thuộc task ghi âm đang chạy.</summary>
    /// <remarks>Chỉ Admin được gọi. Câu phải đã duyệt nội dung, chưa thuộc task ghi âm nào đang chạy.</remarks>
    [HttpPost("/api/admin/free-batches")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(FreeBatchDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<FreeBatchDto>> Create(
        [FromBody] CreateFreeBatchRequest request, CancellationToken ct)
    {
        var batch = await freeBatches.CreateAsync(request, User.GetUserId(), ct);
        return CreatedAtAction(nameof(Get), new { id = batch.FreeBatchId }, batch);
    }

    /// <summary>Gộp các Free Batch và Wave đã hoàn thành; chỉ câu cùng chủ đề còn sẵn sàng được chuyển.</summary>
    /// <remarks>Gửi ít nhất hai nguồn tổng cộng trong `batchIds` và `waveIds`. Chi tiết lô mới lưu mã nguồn để tra lịch sử.</remarks>
    [HttpPost("/api/admin/free-batches/merge")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(FreeBatchDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<FreeBatchDto>> Merge(
        [FromBody] MergeFreeBatchesRequest request, CancellationToken ct)
    {
        var batch = await freeBatches.MergeAsync(request, User.GetUserId(), ct);
        return CreatedAtAction(nameof(Get), new { id = batch.FreeBatchId }, batch);
    }

}
