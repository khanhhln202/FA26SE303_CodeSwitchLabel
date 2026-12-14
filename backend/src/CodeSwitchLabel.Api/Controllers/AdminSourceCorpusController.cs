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
public class AdminSourceCorpusController(
    ISourceVideoService sourceVideos,
    ISourceVideoQualityService quality) : ControllerBase
{
    /// <summary>Tổng hợp kết quả checklist chất lượng của video đã được đánh giá.</summary>
    /// <remarks>Chỉ tính các kết quả đã lưu theo phiên bản checklist hiện hành. Mỗi tiêu chí có số lượt đạt, không đạt và chưa trả lời.</remarks>
    [HttpGet("source-video-quality")]
    [ProducesResponseType(typeof(SourceVideoQualitySummaryDto), StatusCodes.Status200OK)]
    public Task<SourceVideoQualitySummaryDto> QualitySummary(CancellationToken ct)
        => quality.GetSummaryAsync(ct);

    /// <summary>So sánh nhãn LLM và luật với tập chuẩn do hai Reviewer gán độc lập.</summary>
    /// <remarks>Gửi từ 1 đến 200 câu, mỗi câu có văn bản gốc và hai bản gán nhãn độc lập. Kết quả gồm chỉ số Cohen’s kappa giữa hai Reviewer và độ chính xác của hai phương pháp so với nhãn chuẩn.</remarks>
    [HttpPost("source-video-quality/evaluate")]
    [ProducesResponseType(typeof(SourceVideoLabelEvaluationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public Task<SourceVideoLabelEvaluationDto> EvaluateQuality(
        [FromBody] SourceVideoLabelEvaluationRequest request, CancellationToken ct)
        => quality.EvaluateAsync(request, ct);

    /// <summary>Danh sách video nguồn, có lọc theo trạng thái và phân trang.</summary>
    /// <remarks>
    /// Chỉ Admin được xem. `?sort=` nhận `sourceVideoId`, `url`, `status`, `createdAt`;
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

    /// <summary>Gán một Reviewer chịu trách nhiệm cả transcript và nhãn cho video trong task Video.</summary>
    /// <remarks>Chỉ Admin được gọi. Stage xác định bước video đang ở trạng thái sẵn sàng.</remarks>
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

    /// <summary>ZIP chứa transcript, audio và các clip của một video đã duyệt.</summary>
    /// <remarks>Truyền mã video nguồn để tải riêng video đó. Trả 404 nếu video không tồn tại hoặc 409 nếu video chưa đủ điều kiện xuất.</remarks>
    [HttpGet("source-videos/{id:long}/export")]
    [ProducesResponseType(typeof(FileStreamResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ExportVideo(long id, CancellationToken ct)
    {
        var file = await sourceVideos.ExportVideoAsync(id, ct);
        return File(file.Content, file.ContentType, file.FileName);
    }
}
