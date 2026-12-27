using System.ComponentModel.DataAnnotations;
using CodeSwitchLabel.Api.Infrastructure;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeSwitchLabel.Api.Controllers;

[ApiController]
[Route("api/recordings")]
[Tags(ApiTags.Recordings)]
[Authorize]
public class RecordingsController(
    IRecordingService recordingService,
    IReviewService reviewService,
    IAdminRecordingService adminRecordings)
    : ControllerBase
{
    /// <summary>Nộp một bản ghi âm cho một biến thể của cặp câu.</summary>
    /// <remarks>
    /// Gửi nguyên file trình duyệt ghi ra (WebM, OGG, MP4, WAV đều được) — **không chuyển định dạng
    /// ở frontend**. Backend tự chuyển sang WAV 16 kHz mono, đo thời lượng, kiểm tra tự động rồi lưu.
    ///
    /// Mã bản ghi sinh theo mã câu: `r_cs_..._u&lt;speakerId&gt;` hoặc `r_vi_..._u&lt;speakerId&gt;`,
    /// thu lại lần hai trở đi thêm hậu tố `_t2`.
    ///
    /// Chỉ thu câu đã duyệt và không có đề xuất đang chờ. Khi gặp `script_has_pending_proposal`, chờ xử lý
    /// rồi tải lại văn bản. Khi gặp `recording_locked_in_dataset`, bản đang dùng đã thuộc bộ phát hành hoặc
    /// lưu trữ nên không được thay bằng lần thu mới.
    /// </remarks>
    [HttpPost]
    [Authorize(Roles = "Speaker")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(20 * 1024 * 1024 + 64 * 1024)]
    [ProducesResponseType(typeof(UploadRecordingResult), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<UploadRecordingResult>> Upload(
        [FromForm] UploadRecordingForm form, CancellationToken ct)
    {
        await using var stream = form.Audio!.OpenReadStream();

        var result = await recordingService.UploadAsync(
            new UploadRecordingCommand(
                User.GetUserId(),
                form.ScriptId!,
                form.SentenceVariant!.Value,
                form.TaskId,
                stream,
                form.Audio.FileName,
                form.Audio.Length),
            ct);

        return CreatedAtAction(nameof(Get), new { id = result.Recording.RecordingId }, result);
    }

    /// <summary>Danh sách bản ghi, có lọc và phân trang.</summary>
    /// <remarks>
    /// Speaker chỉ thấy bản của chính mình; Reviewer, Task Manager và Admin thấy tất cả.
    ///
    /// `?sort=` nhận `recordingId`, `recordedAt`, `status`, `scriptId`, `durationSec`;
    /// `?dir=asc|desc` (mặc định `asc`). Bỏ trống `sort` thì ra bản thu mới nhất trước.
    ///
    /// Dùng bộ lọc để thu hẹp danh sách trước khi lấy `recordingId`. Phân biệt các lần thu của cùng Speaker
    /// và cùng biến thể để tránh mở nhầm bản cũ.
    /// </remarks>
    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<RecordingDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<RecordingDto>>> Search(
        [FromQuery] RecordingSearchRequest request, CancellationToken ct)
        => Ok(await recordingService.SearchAsync(request, OwnerFilter(), ct));

    /// <summary>Thông tin một bản ghi.</summary>
    /// <remarks>
    /// Speaker chỉ xem được bản của chính mình; Reviewer, Task Manager và Admin xem tất cả.
    /// Trả 404 nếu bản ghi không tồn tại hoặc không thuộc quyền xem của người gọi.
    ///
    /// Đọc trạng thái và biến thể của đúng `recordingId` trước khi nghe hoặc duyệt. Muốn đối chiếu hai bản,
    /// tra thêm bản còn lại theo người đọc và mã câu.
    /// </remarks>
    [HttpGet("{id}")]
    [ProducesResponseType(typeof(RecordingDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<RecordingDto>> Get(string id, CancellationToken ct)
        => Ok(await recordingService.GetAsync(id, OwnerFilter(), ct));

    /// <summary>Lấy link nghe tạm thời.</summary>
    /// <remarks>
    /// Cột cloud_link trong database là địa chỉ cố định của file và không mở trực tiếp được.
    /// Endpoint này ký một link có hạn; trình duyệt tải thẳng từ kho lưu trữ, API không truyền file.
    ///
    /// Xin URL ngay trước lúc phát. Nếu trình phát báo hết hạn, yêu cầu URL mới bằng `recordingId` cũ thay vì
    /// sửa đường dẫn hoặc tải bản ghi lên lại.
    /// </remarks>
    [HttpGet("{id}/audio-url")]
    [ProducesResponseType(typeof(AudioUrlDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AudioUrlDto>> AudioUrl(string id, CancellationToken ct)
        => Ok(await recordingService.GetAudioUrlAsync(id, OwnerFilter(), ct));

    /// <summary>TEAM_010 (yêu cầu 2.4) — nút CHỈ XÓA AUDIO.</summary>
    /// <remarks>
    /// Giữ nguyên câu để Speaker thu lại. Các bản ghi của Speaker khác không bị ảnh hưởng.
    ///
    /// Bắt buộc chọn ít nhất một lý do. Lý do lưu vào `recording.discard_note`, CỐ Ý
    /// không ghi thành lượt duyệt — đây là quyết định dứt điểm, không phải phiếu bầu.
    ///
    /// Chỉ áp dụng khi bản ghi còn pending_review.
    ///
    /// Chọn khi nội dung câu vẫn dùng được nhưng phần âm thanh phải thu lại. Ghi rõ nguyên nhân để người đọc
    /// biết cần sửa gì khi mở danh sách bị từ chối.
    /// </remarks>
    [HttpPost("{id}/reject-audio")]
    [Authorize(Roles = "Reviewer,TaskManager,Admin")]
    [ProducesResponseType(typeof(RejectAudioResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<RejectAudioResult>> RejectAudio(
        string id, [FromBody] RejectAudioRequest request, CancellationToken ct)
        => Ok(await reviewService.RejectAudioAsync(id, User.GetUserId(), request, ct));

    /// <summary>TEAM_010 (yêu cầu 2.4) — nút XÓA HOÀN TOÀN cả văn bản lẫn audio.</summary>
    /// <remarks>
    /// Dành cho câu vô nghĩa hoặc lỗi nghiêm trọng: loại vĩnh viễn để không quay lại
    /// hàng đợi và gây vòng lặp. Thực hiện bằng **xoá mềm** — câu chuyển sang
    /// `deactivated` nên trigger rút nó khỏi mọi hàng đợi; dữ liệu vẫn còn để truy vết.
    ///
    /// Mọi bản ghi của cặp câu chuyển sang `rejected` và mọi task chứa câu đó bị trừ
    /// chỉ tiêu, nên task có thể tự rời trạng thái `Completed`.
    ///
    /// Kiểm tra cả văn bản CS và VI trước khi loại cặp. Với tiếng ồn hoặc lỗi phát âm của riêng một người,
    /// chuyển sang reject-audio để giữ câu cho các lượt thu sau.
    /// </remarks>
    [HttpPost("{id}/discard-pair")]
    [Authorize(Roles = "Reviewer,TaskManager,Admin")]
    [ProducesResponseType(typeof(DiscardPairResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<DiscardPairResult>> DiscardPair(
        string id, [FromBody] DiscardPairRequest request, CancellationToken ct)
        => Ok(await reviewService.DiscardPairAsync(id, User.GetUserId(), request, ct));

    /// <summary>Admin xem bản ghi theo CẶP.</summary>
    /// <remarks>
    /// Trạng thái cặp do BE chốt bằng cùng luật với lịch sử Reviewer/Speaker: một bản bị từ chối
    /// thì cả cặp từ chối; đủ cả hai bản đạt mới là đạt; còn lại là đang chờ. Mỗi biến thể chỉ
    /// lấy lần thu MỚI NHẤT; lượt duyệt trả kèm tên người duyệt.
    ///
    /// Kiểm tra ID và trạng thái từng biến thể trước khi chọn dữ liệu xuất. Dùng trạng thái tổng hợp của cặp
    /// để lọc, tránh kết luận từ riêng bản CS.
    /// </remarks>
    [SharedRead]
    [HttpGet("/api/admin/recordings")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(PagedResult<AdminRecordingPairDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<AdminRecordingPairDto>>> AdminPairs(
        [FromQuery] PairSearch query, CancellationToken ct)
        => Ok(await adminRecordings.GetPairsAsync(query, ct));

    /// <summary>Thống kê cặp bản ghi cho trang quản trị.</summary>
    /// <remarks>Đếm trạng thái và thời lượng của lần thu mới nhất mỗi biến thể, bỏ các cặp không qua kiểm tra âm thanh.</remarks>
    [SharedRead]
    [HttpGet("/api/admin/recordings/summary"), Authorize(Roles = "Admin")]
    public Task<RecordingSummary> Summary(CancellationToken ct) => adminRecordings.SummaryAsync(ct);

    /// <summary>Danh sách bộ lọc bản ghi.</summary>
    /// <remarks>Lấy tên người nói và chủ đề một lần để lọc trên toàn bộ kho mà không tải từng trang bản ghi.</remarks>
    [SharedRead]
    [HttpGet("/api/admin/recordings/filters"), Authorize(Roles = "Admin")]
    public Task<RecordingFilters> Filters(CancellationToken ct) => adminRecordings.FiltersAsync(ct);

    /// <summary>Speaker chỉ được đụng tới bản ghi của mình; các vai khác thì không giới hạn.</summary>
    private long? OwnerFilter() => User.IsInRole("Speaker") ? User.GetUserId() : null;
}

public class UploadRecordingForm
{
    [Required(ErrorMessage = "Chưa đính kèm file âm thanh.")]
    public IFormFile? Audio { get; set; }

    /// <summary>Mã cặp câu, ví dụ s_211000001.</summary>
    [Required(ErrorMessage = "Thiếu scriptId.")]
    public string? ScriptId { get; set; }

    /// <summary>CodeSwitching hoặc PureVietnamese.</summary>
    [Required(ErrorMessage = "Phải chọn đang đọc bản nào: CodeSwitching hay PureVietnamese.")]
    public SentenceVariant? SentenceVariant { get; set; }

    /// <summary>Để trống nếu thu tự do, không thuộc task nào.</summary>
    public long? TaskId { get; set; }
}
