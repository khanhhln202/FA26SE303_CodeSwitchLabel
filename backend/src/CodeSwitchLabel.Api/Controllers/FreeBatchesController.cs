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
[Tags(ApiTags.Tasks)]
[Authorize(Roles = "TaskManager,Admin")]
public class FreeBatchesController(IFreeBatchService freeBatches) : ControllerBase
{
    /// <summary>Danh sách Free Batch và số câu hiện còn sẵn sàng giao.</summary>
    /// <remarks>Có lọc theo trạng thái và phân trang. Mọi vai được xem, ghi chỉ Task Manager/Admin.</remarks>
    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<FreeBatchDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<FreeBatchDto>>> List(
        [FromQuery] PageRequest request,
        [FromQuery] string? status,
        CancellationToken ct)
        => Ok(await freeBatches.SearchAsync(request, status, ct));

    /// <summary>Câu Speaker đóng góp ngoài task, đã được duyệt và còn sẵn sàng theo chủ đề.</summary>
    /// <remarks>Reviewer và Speaker dùng để xem câu có thể ghi âm. Có lọc theo chủ đề và phân trang.</remarks>
    [HttpGet("contribution-pool")]
    [ProducesResponseType(typeof(PagedResult<FreeBatchScriptDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<FreeBatchScriptDto>>> ContributionPool(
        [FromQuery] ContributionPoolQuery query, CancellationToken ct)
        => Ok(await freeBatches.GetContributionPoolAsync(query, ct));

    /// <summary>Danh sách kho câu tự do theo từng Domain (bao gồm câu đóng góp tự do đã duyệt và dữ liệu FreeBatch đã di trú).</summary>
    [HttpGet("domain-pools")]
    [ProducesResponseType(typeof(IReadOnlyList<DomainPoolDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<DomainPoolDto>>> DomainPools(CancellationToken ct)
        => Ok(await freeBatches.GetDomainPoolsAsync(ct));

    /// <summary>Danh sách câu trong kho tự do của một Domain.</summary>
    [HttpGet("domain-pools/{domain}/scripts")]
    [ProducesResponseType(typeof(PagedResult<FreeBatchScriptDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<FreeBatchScriptDto>>> DomainPoolScripts(
        string domain, [FromQuery] PageRequest request, CancellationToken ct)
        => Ok(await freeBatches.GetDomainPoolScriptsAsync(domain, request, ct));

    /// <summary>Danh sách kho câu theo từng Task đóng góp.</summary>
    [HttpGet("task-pools")]
    [ProducesResponseType(typeof(IReadOnlyList<TaskPoolDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<TaskPoolDto>>> TaskPools(CancellationToken ct)
        => Ok(await freeBatches.GetTaskPoolsAsync(User.GetUserId(), User.IsInRole("Admin"), ct));

    /// <summary>Danh sách câu thuộc kho của một Task đóng góp.</summary>
    [HttpGet("task-pools/{taskId:long}/scripts")]
    [ProducesResponseType(typeof(PagedResult<FreeBatchScriptDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PagedResult<FreeBatchScriptDto>>> TaskPoolScripts(
        long taskId, [FromQuery] PageRequest request, CancellationToken ct)
        => Ok(await freeBatches.GetTaskPoolScriptsAsync(taskId, request, User.GetUserId(), User.IsInRole("Admin"), ct));

    /// <summary>Chi tiết câu trong Free Batch, giữ mã và nguồn gốc của từng script.</summary>
    /// <remarks>Trả 404 nếu câu không tồn tại hoặc đã không còn sẵn sàng.</remarks>
    [HttpGet("{id:long}")]
    [ProducesResponseType(typeof(FreeBatchDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<FreeBatchDto>> Get(long id, CancellationToken ct)
        => Ok(await freeBatches.GetAsync(id, ct));

    /// <summary>Câu trong Free Batch, có phân trang.</summary>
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
