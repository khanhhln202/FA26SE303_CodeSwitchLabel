using CodeSwitchLabel.Api.Infrastructure;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeSwitchLabel.Api.Controllers;

[ApiController]
[Route("api/free-batches")]
[Tags(ApiTags.Tasks)]
[Authorize(Roles = "TaskManager,Admin")]
public class FreeBatchesController(IFreeBatchService freeBatches) : ControllerBase
{
    /// <summary>Danh sách Free Batch và số câu hiện còn sẵn sàng giao.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<FreeBatchDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<FreeBatchDto>>> List(
        [FromQuery] PageRequest request,
        [FromQuery] string? status,
        CancellationToken ct)
        => Ok(await freeBatches.SearchAsync(request, status, ct));

    /// <summary>Chi tiết câu trong Free Batch, giữ mã và nguồn gốc của từng script.</summary>
    [HttpGet("{id:long}")]
    [ProducesResponseType(typeof(FreeBatchDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<FreeBatchDto>> Get(long id, CancellationToken ct)
        => Ok(await freeBatches.GetAsync(id, ct));

    /// <summary>Tạo Free Batch từ các câu đã duyệt, chưa ghi âm và chưa thuộc task ghi âm đang chạy.</summary>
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

    /// <summary>Gộp các lô; chỉ câu sẵn sàng được chuyển sang lô mới.</summary>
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
