using CodeSwitchLabel.Api.Infrastructure;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeSwitchLabel.Api.Controllers;

/// <summary>
/// Gửi một video YouTube vào corpus hội thoại. Chỉ ghi hàng đợi rồi trả về ngay;
/// việc tải và phiên âm do <see cref="BackgroundJobs.SourceVideoWorker"/> làm nền.
/// </summary>
/// <remarks>
/// Chỉ Speaker, Task Manager và Admin được gọi. Speaker có tối đa ba video đang chờ xử lý;
/// Task Manager và Admin không bị giới hạn này. Video trùng URL đã từng gửi thì trả 409.
/// </remarks>
[ApiController]
[Route("api/source-videos")]
[Tags(ApiTags.SourceCorpus)]
[Authorize(Roles = "Speaker,TaskManager,Admin")]
public class SourceVideosController(ISourceVideoService sourceVideos) : ControllerBase
{
    /// <summary>Gửi MP3 hoặc MP4 vào cùng hàng đợi phiên âm. Tối đa 24 MB.</summary>
    [HttpPost("upload")]
    [RequestSizeLimit(25_000_000)]
    public async Task<ActionResult<SourceVideoDto>> Upload(IFormFile file, CancellationToken ct)
    {
        await using var input = file.OpenReadStream();
        var video = await sourceVideos.UploadAsync(input, Path.GetExtension(file.FileName), User.GetUserId(), ct);
        return CreatedAtAction(nameof(Get), new { id = video.SourceVideoId }, video);
    }

    /// <summary>Gửi một video YouTube, TikTok hoặc Facebook vào corpus hội thoại.</summary>
    /// <remarks>
    /// Chỉ ghi hàng đợi rồi trả về ngay; việc tải và phiên âm do BackgroundJobs làm nền.
    /// Người gửi phải là Speaker, Task Manager hoặc Admin. Video trùng URL đã từng gửi thì trả 409.
    /// </remarks>
    [HttpPost]
    [ProducesResponseType(typeof(SourceVideoDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<SourceVideoDto>> Submit(
        [FromBody] SubmitSourceVideoRequest request, CancellationToken ct)
    {
        var video = await sourceVideos.SubmitAsync(request, User.GetUserId(), ct);
        return CreatedAtAction(nameof(Get), new { id = video.SourceVideoId }, video);
    }

    /// <summary>Người gửi xem tiến độ; Admin xem được mọi video.</summary>
    /// <remarks>
    /// Trả trạng thái xử lý/duyệt của cả hai bước, số lần thử và liên kết với corpus
    /// nếu đã hoàn tất. Speaker chỉ xem video của chính mình; Admin xem được mọi video.
    /// </remarks>
    [HttpGet("{id:long}")]
    [ProducesResponseType(typeof(SourceVideoDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<SourceVideoDto> Get(long id, CancellationToken ct)
    {
        var isAdmin = User.IsInRole("Admin");
        return await sourceVideos.GetAsync(id, User.GetUserId(), isAdmin, ct);
    }
}
