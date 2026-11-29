using CodeSwitchLabel.Api.Infrastructure;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeSwitchLabel.Api.Controllers;

/// <summary>Theo dõi job tải video, thử lại job hỏng và tải ZIP corpus đã duyệt.</summary>
[ApiController]
[Route("api/admin")]
[Tags(ApiTags.SourceCorpus)]
[Authorize(Roles = "Admin")]
public class AdminSourceCorpusController(ISourceVideoService sourceVideos) : ControllerBase
{
    /// <summary>Danh sách video nguồn, có lọc theo trạng thái và phân trang.</summary>
    /// <remarks>
    /// Chỉ Admin và Reviewer mới xem được. `?sort=` nhận `sourceVideoId`, `url`, `status`, `createdAt`;
    /// `?dir=asc|desc` (mặc định `asc`). Bỏ trống `sort` thì ra video mới nhất trước.
    /// </remarks>
    [HttpGet("source-videos")]
    [ProducesResponseType(typeof(PagedResult<SourceVideoListItem>), StatusCodes.Status200OK)]
    public async Task<PagedResult<SourceVideoListItem>> List(
        [FromQuery] PageRequest page,
        [FromQuery] SourceVideoStatus? status,
        CancellationToken ct)
    {
        return await sourceVideos.ListAsync(page, status, ct);
    }

    /// <summary>Đưa job Failed về hàng đợi và đặt lại số lần thử.</summary>
    /// <remarks>Chỉ Admin được gọi. Sau khi retry, job sẽ được worker xử lý lại sau khoảng chờ.</remarks>
    [HttpPost("source-videos/{id:long}/retry")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Retry(long id, CancellationToken ct)
    {
        await sourceVideos.RetryAsync(id, ct);
        return NoContent();
    }

    /// <summary>Gán Reviewer riêng cho một video ở bước transcript hoặc nhãn.</summary>
    /// <remarks>Chỉ Admin được gọi. Một video chỉ được gán cho một Reviewer tại mỗi bước; gán lại sẽ thay thế Reviewer cũ.</remarks>
    [HttpPut("source-videos/{id:long}/reviewer")]
    [ProducesResponseType(typeof(SourceVideoDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<SourceVideoDto> AssignReviewer(
        long id, [FromBody] AssignSourceVideoReviewerRequest request, CancellationToken ct)
        => await sourceVideos.AssignReviewerAsync(id, request, ct);

    /// <summary>ZIP gồm transcript ở JSON/SRT/TSV/TXT/VTT và âm thanh WAV của video đã duyệt.</summary>
    /// <remarks>Chỉ Admin được gọi. ZIP bao gồm các file transcript theo định dạng đã chọn và file âm thanh WAV tương ứng.</remarks>
    [HttpGet("source-corpus/export")]
    [ProducesResponseType(typeof(FileStreamResult), StatusCodes.Status200OK)]
    public async Task<IActionResult> Export(CancellationToken ct)
    {
        var file = await sourceVideos.ExportAsync(ct);
        return File(file.Content, file.ContentType, file.FileName);
    }
}
