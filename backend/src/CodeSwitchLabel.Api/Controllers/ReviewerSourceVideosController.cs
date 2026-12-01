using CodeSwitchLabel.Api.Infrastructure;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeSwitchLabel.Api.Controllers;

/// <summary>
/// Hàng chờ Reviewer cho corpus hội thoại, tách theo bước transcript và nhãn.
/// </summary>
/// <remarks>Chỉ Reviewer được gọi. Mỗi Reviewer chỉ giữ một video trong mỗi bước cùng lúc.</remarks>
[ApiController]
[Route("api/reviewer/source-videos")]
[Tags(ApiTags.SourceCorpus)]
[Authorize(Roles = "Reviewer")]
public class ReviewerSourceVideosController(ISourceVideoService sourceVideos) : ControllerBase
{
    /// <summary>Nhận video kế tiếp của task Video ở bước transcript hoặc labels. 204 nếu hàng bước đó rỗng.</summary>
    /// <remarks>
    /// Bắt buộc truyền `taskId`; truyền `?stage=Transcript|Labels`, mặc định là Transcript.
    /// Một Reviewer chỉ giữ một video trong mỗi bước cùng lúc; claim được giữ tới khi hoàn tất
    /// hoặc được quản lý đổi phân công, không hết hạn theo thời gian.
    /// </remarks>
    [HttpGet("next")]
    [ProducesResponseType(typeof(SourceVideoDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult<SourceVideoDto>> Next(
        [FromQuery, System.ComponentModel.DataAnnotations.Range(1, long.MaxValue)] long taskId,
        [FromQuery] SourceVideoReviewStage stage = SourceVideoReviewStage.Transcript,
        CancellationToken ct = default)
    {
        var video = await sourceVideos.ClaimNextAsync(User.GetUserId(), taskId, ct, stage);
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
    [HttpPatch("{id:long}/segments/{segmentId:long}/progress")]
    [ProducesResponseType(typeof(SourceVideoDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<SourceVideoDto> SetSegmentProgress(
        long id, long segmentId, [FromBody] SetSourceSegmentProgressRequest request, CancellationToken ct)
        => await sourceVideos.SetSegmentProgressAsync(
            id, segmentId, User.GetUserId(), request, ct);

    /// <summary>Hoàn tất bước sửa transcript và chuyển video sang chờ duyệt nhãn.</summary>
    /// <remarks>Chỉ Reviewer đang giữ video đó mới gọi được. Sau khi duyệt, video chuyển sang bước nhãn.</remarks>
    [HttpPost("{id:long}/approve-transcript")]
    [ProducesResponseType(typeof(SourceVideoDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<SourceVideoDto> ApproveTranscript(long id, CancellationToken ct)
        => await sourceVideos.ApproveTranscriptAsync(id, User.GetUserId(), ct);

    /// <summary>Cập nhật nhãn V/N cho các segment trong bước duyệt nhãn.</summary>
    /// <remarks>Chỉ Reviewer đang giữ video đó mới gọi được. Đầu vào là toàn bộ danh sách segment có nhãn.</remarks>
    [HttpPut("{id:long}/labels")]
    [ProducesResponseType(typeof(SourceVideoDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<SourceVideoDto> SaveLabels(
        long id, [FromBody] SaveSourceSegmentLabelsRequest request, CancellationToken ct)
        => await sourceVideos.SaveLabelsAsync(id, User.GetUserId(), request, ct);

    /// <summary>Dùng LLM hiện có để đề xuất vi/en cho các segment chưa gán nhãn.</summary>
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
}
