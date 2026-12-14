using CodeSwitchLabel.Api.Infrastructure;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeSwitchLabel.Api.Controllers;

/// <summary>
/// Hàng chờ Reviewer cho corpus hội thoại, hỗ trợ cả duyệt hai bước và duyệt kết hợp.
/// </summary>
/// <remarks>Chỉ Reviewer được gọi. Reviewer có thể giữ nhiều video trong mỗi bước cùng lúc.</remarks>
[ApiController]
[Route("api/reviewer/source-videos")]
[Tags(ApiTags.SourceCorpus)]
[Authorize(Roles = "Reviewer")]
public class ReviewerSourceVideosController(
    ISourceVideoService sourceVideos,
    ISourceVideoQualityService quality) : ControllerBase
{
    /// <summary>Tiêu chí và phiên bản checklist cần xác nhận khi duyệt video kết hợp.</summary>
    /// <remarks>Dùng mã tiêu chí và phiên bản trả về khi gửi kết quả checklist ở bước lưu hoặc duyệt video.</remarks>
    [HttpGet("checklist")]
    [ProducesResponseType(typeof(SourceVideoQualityChecklistDto), StatusCodes.Status200OK)]
    public SourceVideoQualityChecklistDto GetChecklist() => quality.GetChecklist();

    /// <summary>Nhận video kế tiếp ở bước transcript, labels hoặc kết hợp. 204 nếu hàng chờ rỗng.</summary>
    /// <remarks>
    /// `stage=Combined` nhận cả video chờ transcript hoặc nhãn cho cùng một lượt duyệt.
    /// `taskId` là tuỳ chọn; bỏ trống để nhận video từ mọi task được giao. `stage` cũng tuỳ chọn:
    /// nếu bỏ trống, hệ thống ưu tiên video đang chờ duyệt nhãn rồi mới nhận transcript.
    /// Có thể truyền `sourceVideoId` để mở/nhận một video cụ thể đã được giao.
    /// </remarks>
    [HttpGet("next")]
    [ProducesResponseType(typeof(SourceVideoDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult<SourceVideoDto>> Next(
        [FromQuery, System.ComponentModel.DataAnnotations.Range(1, long.MaxValue)] long? taskId = null,
        [FromQuery] SourceVideoReviewStage? stage = null,
        [FromQuery, System.ComponentModel.DataAnnotations.Range(1, long.MaxValue)] long? sourceVideoId = null,
        CancellationToken ct = default)
    {
        var video = await sourceVideos.ClaimNextAsync(User.GetUserId(), taskId, ct, stage, sourceVideoId);
        return video is null ? NoContent() : Ok(video);
    }

    /// <summary>Ghi đè toàn bộ danh sách câu của video đang giữ.</summary>
    /// <remarks>
    /// Chỉ Reviewer đang giữ video đó mới gọi được. Đầu vào là toàn bộ danh sách segment,
    /// các segment không nằm trong danh sách sẽ bị xoá. Trả 409 nếu video không còn được giữ.
    /// </remarks>
    [HttpPut("{id:long}/segments")]
    [ProducesResponseType(typeof(SourceVideoDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<SourceVideoDto> SaveSegments(
        long id, [FromBody] SaveSourceSegmentsRequest request, CancellationToken ct)
    {
        return await sourceVideos.SaveSegmentsAsync(id, User.GetUserId(), request, ct);
    }

    /// <summary>Đánh dấu hoặc bỏ dấu câu đã kiểm tra để tiếp tục duyệt video sau này.</summary>
    /// <remarks>Reviewer đang giữ video gửi `stage` và `completed` cho đoạn cần cập nhật. Trả về video cùng tiến độ đã lưu.</remarks>
    [HttpPatch("{id:long}/segments/{segmentId:long}/progress")]
    [ProducesResponseType(typeof(SourceVideoDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<SourceVideoDto> SetSegmentProgress(
        long id, long segmentId, [FromBody] SetSourceSegmentProgressRequest request, CancellationToken ct)
        => await sourceVideos.SetSegmentProgressAsync(
            id, segmentId, User.GetUserId(), request, ct);

    /// <summary>Hoàn tất transcript, tự gợi ý nhãn và chuyển video sang chờ duyệt nhãn.</summary>
    /// <remarks>
    /// Chỉ Reviewer đang giữ video đó mới gọi được. Nếu dịch vụ AI không khả dụng hoặc trả kết quả
    /// không hợp lệ, hệ thống dùng bộ luật để gợi ý nhãn và tagged text.
    /// </remarks>
    [HttpPost("{id:long}/approve-transcript")]
    [ProducesResponseType(typeof(SourceVideoDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<SourceVideoDto> ApproveTranscript(long id, CancellationToken ct)
        => await sourceVideos.ApproveTranscriptAsync(id, User.GetUserId(), ct);

    /// <summary>Cập nhật nhãn và nội dung các segment trong bước duyệt nhãn; có thể thêm câu mới.</summary>
    /// <remarks>Chỉ Reviewer đang giữ video đó mới gọi được. Gửi danh sách đầy đủ theo position; câu mới cần startSec, endSec và text.</remarks>
    [HttpPut("{id:long}/labels")]
    [ProducesResponseType(typeof(SourceVideoDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<SourceVideoDto> SaveLabels(
        long id, [FromBody] SaveSourceSegmentLabelsRequest request, CancellationToken ct)
        => await sourceVideos.SaveLabelsAsync(id, User.GetUserId(), request, ct);

    /// <summary>Lưu đồng thời transcript và nhãn trong lượt duyệt kết hợp.</summary>
    /// <remarks>Gửi danh sách đoạn theo thứ tự vị trí liên tục từ 1 và có thể kèm kết quả checklist đang làm. Video vẫn ở bước duyệt kết hợp để Reviewer tiếp tục chỉnh sửa.</remarks>
    [HttpPut("{id:long}/review")]
    [ProducesResponseType(typeof(SourceVideoDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<SourceVideoDto> SaveCombinedReview(
        long id, [FromBody] SaveCombinedSourceVideoReviewRequest request, CancellationToken ct)
        => await sourceVideos.SaveCombinedReviewAsync(id, User.GetUserId(), request, ct);

    /// <summary>Gợi ý hoặc kiểm tra lại nhãn vi/en cho các segment chưa được Reviewer duyệt.</summary>
    /// <remarks>Reviewer đang giữ video gọi sau khi cập nhật transcript. Phản hồi trả về video cùng các nhãn gợi ý để Reviewer kiểm tra.</remarks>
    [HttpPost("{id:long}/suggest-labels")]
    [ProducesResponseType(typeof(SourceVideoDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<SourceVideoDto> SuggestLabels(long id, CancellationToken ct)
        => await sourceVideos.SuggestLabelsAsync(id, User.GetUserId(), ct);

    /// <summary>Cắt clip WAV từng câu và đánh dấu hoàn tất sau khi cả hai bước được duyệt.</summary>
    /// <remarks>
    /// Sau khi duyệt, video được gắn dấu hoàn tất và rút khỏi hàng đợi của Reviewer.
    /// Trả 409 nếu video đã được duyệt hoặc không còn được giữ.
    /// </remarks>
    [HttpPost("{id:long}/approve")]
    [ProducesResponseType(typeof(SourceVideoDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<SourceVideoDto> Approve(long id, CancellationToken ct)
    {
        return await sourceVideos.ApproveAsync(id, User.GetUserId(), ct);
    }

    /// <summary>Hoàn tất transcript, nhãn và checklist trong một lượt duyệt.</summary>
    /// <remarks>Reviewer đang giữ video gửi kết quả checklist để duyệt. Mọi đoạn đã lưu phải có nhãn và văn bản gắn nhãn hợp lệ. Khi duyệt thành công, hệ thống cắt clip từ audio nguồn.</remarks>
    [HttpPost("{id:long}/approve-combined")]
    [ProducesResponseType(typeof(SourceVideoDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<SourceVideoDto> ApproveCombined(
        long id, [FromBody] ApproveCombinedSourceVideoReviewRequest request, CancellationToken ct)
        => await sourceVideos.ApproveCombinedAsync(id, User.GetUserId(), request, ct);
}
