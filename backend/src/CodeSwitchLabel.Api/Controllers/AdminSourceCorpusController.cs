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
    /// <remarks>
    /// Chỉ tính các kết quả đã lưu theo phiên bản checklist hiện hành. Mỗi tiêu chí có số lượt đạt, không đạt và chưa trả lời.
    ///
    /// Đọc số lượt có câu trả lời của từng tiêu chí trước khi so sánh tỷ lệ. Giữ riêng các mục chưa trả lời
    /// để tránh tính nhầm thành lượt không đạt.
    /// </remarks>
    [HttpGet("source-video-quality")]
    [ProducesResponseType(typeof(SourceVideoQualitySummaryDto), StatusCodes.Status200OK)]
    public Task<SourceVideoQualitySummaryDto> QualitySummary(CancellationToken ct)
        => quality.GetSummaryAsync(ct);

    /// <summary>Đối chiếu nhãn và bản dịch của một câu, không lưu thay đổi.</summary>
    /// <remarks>
    /// Dùng sourceSegmentId của câu trong video, không dùng số thứ tự. Chỉ số từ bắt đầu từ 0
    /// sau chuẩn hóa. Thao tác gọi mô hình đối chiếu, không nhận việc hay thay đổi kết quả của Reviewer.
    /// Đặt preview=true để đối chiếu bản gợi ý trong bộ nhớ, không ghi vào câu gốc.
    /// </remarks>
    [HttpPost("source-videos/{id:long}/segments/{segmentId:long}/audit")]
    [ProducesResponseType(typeof(SegmentLabelAuditDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public Task<SegmentLabelAuditDto> AuditSegment(long id, long segmentId, CancellationToken ct,
        [FromQuery] bool preview = false)
        => sourceVideos.AuditSegmentAsync(id, segmentId, ct, preview);

    /// <summary>So sánh nhãn LLM và luật với tập chuẩn do hai Reviewer gán độc lập.</summary>
    /// <remarks>
    /// Gửi từ 1 đến 200 câu, mỗi câu có văn bản gốc và hai bản gán nhãn độc lập. Kết quả gồm chỉ số Cohen’s kappa giữa hai Reviewer và độ chính xác của hai phương pháp so với nhãn chuẩn.
    ///
    /// Dùng cùng một câu gốc cho hai bản nhãn cần so sánh. Xem mức đồng thuận giữa người gán nhãn riêng với
    /// kết quả so khớp từng đoạn.
    /// </remarks>
    [HttpPost("source-video-quality/evaluate")]
    [ProducesResponseType(typeof(SourceVideoLabelEvaluationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public Task<SourceVideoLabelEvaluationDto> EvaluateQuality(
        [FromBody] SourceVideoLabelEvaluationRequest request, CancellationToken ct)
        => quality.EvaluateAsync(request, ct);

    /// <summary>Danh sách video nguồn, có lọc theo trạng thái và phân trang.</summary>
    /// <remarks>
    /// `?sort=` nhận `sourceVideoId`, `url`, `status`, `createdAt`;
    /// `?dir=asc|desc` (mặc định `asc`). Bỏ trống `sort` thì ra video mới nhất trước.
    ///
    /// Lưu `sourceVideoId` của dòng cần xử lý. Kiểm tra trạng thái mới nhất trước khi giao người duyệt hoặc
    /// yêu cầu chạy lại để tránh thao tác trên dữ liệu cũ.
    /// </remarks>
    [SharedRead]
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
    /// <remarks>
    /// Sau khi retry, job sẽ được worker xử lý lại sau khoảng chờ.
    ///
    /// Sau khi gửi, tra lại đúng `sourceVideoId` trong danh sách quản trị. Việc nhận yêu cầu chạy lại chưa
    /// xác nhận rằng đã có transcript mới.
    /// </remarks>
    [HttpPost("source-videos/{id:long}/retry")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Retry(long id, CancellationToken ct)
    {
        await sourceVideos.RetryAsync(id, ct);
        return NoContent();
    }

    /// <summary>Gán một Reviewer chịu trách nhiệm cả transcript và nhãn cho video trong task Video.</summary>
    /// <remarks>
    /// Stage xác định bước video đang ở trạng thái sẵn sàng.
    ///
    /// Chọn người phụ trách đúng bước transcript hoặc labels. Khi video chuyển bước, đọc lại trạng thái và
    /// người được giao ở bước mới trước khi thay đổi.
    /// </remarks>
    [HttpPut("source-videos/{id:long}/reviewer")]
    [ProducesResponseType(typeof(SourceVideoDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<SourceVideoDto> AssignReviewer(
        long id, [FromBody] AssignSourceVideoReviewerRequest request, CancellationToken ct)
        => await sourceVideos.AssignReviewerAsync(id, request, ct);

    /// <summary>ZIP gồm transcript ở JSON/SRT/TSV/TXT/VTT và âm thanh WAV của video đã duyệt.</summary>
    /// <remarks>
    /// ZIP bao gồm các file transcript theo định dạng đã chọn và file âm thanh WAV tương ứng.
    ///
    /// Dùng khi cần xuất nhiều video. Kiểm tra danh sách tệp sau khi giải nén và đối chiếu từng transcript
    /// với âm thanh cùng nguồn.
    /// </remarks>
    [HttpGet("source-corpus/export")]
    [ProducesResponseType(typeof(FileStreamResult), StatusCodes.Status200OK)]
    public async Task<IActionResult> Export(CancellationToken ct)
    {
        var file = await sourceVideos.ExportAsync(ct);
        return File(file.Content, file.ContentType, file.FileName);
    }

    /// <summary>ZIP chứa transcript, audio và các clip của một video đã duyệt.</summary>
    /// <remarks>
    /// Truyền mã video nguồn để tải riêng video đó. Trả 404 nếu video không tồn tại hoặc 409 nếu video chưa đủ điều kiện xuất.
    ///
    /// Dùng khi cần tái xuất một nguồn cụ thể. Nếu gặp 409, tra trạng thái duyệt của video trước khi thử xuất
    /// lại.
    /// </remarks>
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
