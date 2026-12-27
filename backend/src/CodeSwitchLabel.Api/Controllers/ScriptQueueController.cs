using CodeSwitchLabel.Api.Infrastructure;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Repositories;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeSwitchLabel.Api.Controllers;

/// <summary>
/// TEAM_010 — hàng đợi văn bản chung (yêu cầu 2.1).
/// Speaker lấy gói ghi âm từ task_script.
/// </summary>
/// <remarks>Chỉ Reviewer, Task Manager và Admin được gọi. Hàng đợi dùng FIFO, mỗi câu giữ chỗ theo TTL.</remarks>
[ApiController]
[Tags(ApiTags.TextReview)]
[Authorize]
public class ScriptQueueController(IScriptQueueService queue, ITaskRepository tasks) : ControllerBase
{
    /// <summary>Lấy câu văn bản chờ duyệt kế tiếp theo thứ tự FIFO.</summary>
    /// <remarks>
    /// Mỗi câu chỉ **một lượt duyệt** (yêu cầu 2.3). Câu được giữ lại cho người gọi
    /// trong khoảng thời gian lấy từ `queue.claim_ttl_minutes`; hết hạn thì người khác
    /// lấy lại được, nên đóng tab không làm kẹt câu.
    ///
    /// Truyền `taskId` thì chỉ nhận câu trong lô của task đó — câu đã được Task
    /// Manager giao cho người khác thì không lấy được.
    ///
    /// Hết câu thì trả `204 No Content`, không phải danh sách rỗng.
    ///
    /// Chỉ lấy câu khi đã sẵn sàng duyệt vì thao tác có giữ chỗ. Dùng `scriptId` trả về để gửi quyết định
    /// trước khi chọn câu khác.
    /// </remarks>
    [HttpGet("api/reviewer/scripts/next")]
    [Authorize(Roles = "Reviewer")]
    [ProducesResponseType(typeof(ScriptDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<ScriptDetailDto>> NextForTextReview(long? taskId, CancellationToken ct)
    {
        var script = await queue.ClaimNextForTextReviewAsync(User.GetUserId(), taskId, ct);
        return script is null ? NoContent() : Ok(script);
    }

    /// <summary>Danh sách câu đóng góp đang chờ duyệt — cho màn hình duyệt của Reviewer.</summary>
    /// <remarks>
    /// Khác `GET /api/reviewer/scripts/next`: đường đó đưa **một** câu và giữ chỗ cho người gọi,
    /// hợp với lối làm tuần tự. Đường này chỉ **đọc** cả danh sách để người duyệt tự chọn, không
    /// giữ chỗ câu nào.
    ///
    /// Mỗi dòng có tên người đóng góp, và `canReview` cho biết bấm vào duyệt được ngay không —
    /// `blocker: AssignedToOtherTask` nghĩa là Task Manager đã chia câu đó vào lô người khác.
    /// Đặt `onlyReviewable=true` để bỏ hẳn những câu đó khỏi danh sách.
    ///
    /// Không kèm alignment: bấm vào một dòng thì gọi `GET /api/scripts/{id}` lấy đầy đủ cho
    /// khung bên phải, gồm nghĩa từng từ tiếng Anh và lịch sử duyệt.
    ///
    /// Không truyền `taskId` thì chỉ thấy câu đóng góp ngoài task; truyền `taskId` thì chỉ thấy
    /// câu được tạo trong task đó. Báo lỗi luôn nằm trong kho tự do của `pending-items`.
    ///
    /// Duyệt hoặc từ chối vẫn dùng `POST /api/scripts/{id}/review` với `action` là
    /// `Accepted` hoặc `Rejected` — không có endpoint riêng.
    ///
    /// Dùng để xem trước nhiều câu mà không nhận giữ từng mục. Khi bắt đầu duyệt, kiểm tra lại quyền xử lý vì
    /// hàng đợi có thể đã thay đổi.
    /// </remarks>
    [HttpGet("api/reviewer/contributions")]
    [Authorize(Roles = "Reviewer")]
    [ProducesResponseType(typeof(PagedResult<ContributionReviewItemDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<ContributionReviewItemDto>>> PendingContributions(
        [FromQuery] ContributionSearchRequest request, CancellationToken ct)
        => Ok(await queue.ListPendingContributionsAsync(User.GetUserId(), request, ct));

    /// <summary>Danh sách câu đóng góp gắn với task Review được giao cho Reviewer.</summary>
    /// <remarks>
    /// Truyền mã task Review để lấy các câu đang chờ duyệt trong task đóng góp ghép cặp. Hỗ trợ lọc theo chủ đề và phân trang.
    ///
    /// Truyền ID nhiệm vụ duyệt được giao, tránh nhầm với ID nhiệm vụ đóng góp tạo ra câu. Dùng kết quả để
    /// kiểm tra đúng nguồn trước khi quyết định.
    /// </remarks>
    [HttpGet("api/reviewer/tasks/{id:long}/contributions")]
    [Authorize(Roles = "Reviewer")]
    [ProducesResponseType(typeof(PagedResult<ContributionReviewItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedResult<ContributionReviewItemDto>>> PairedContributions(
        long id, [FromQuery] ContributionSearchRequest request, CancellationToken ct)
        => Ok(await queue.ListContributionsForReviewTaskAsync(User.GetUserId(), id, request, ct));

    /// <summary>Hàng đợi chờ thống nhất: câu đóng góp (contribution) và báo lỗi (report).</summary>
    /// <remarks>
    /// Không truyền `taskId` thì trả kho duyệt tự do: câu đóng góp ngoài task và các câu Speaker báo lỗi.
    /// Truyền `taskId` thì chỉ trả câu đóng góp được tạo trong task đó; task phải được giao cho Reviewer.
    /// Dùng `?type=contribution|report|all` (mặc định all), `?domain=` lọc chủ đề,
    /// `?page=` và `?pageSize=` phân trang. `report` chỉ có trong kho tự do; báo lỗi phát sinh
    /// trong task ghi âm sẽ tự quay về kho tự do sau khi Speaker gửi.
    ///
    /// Chọn rõ phạm vi khi chuyển giữa kho tự do và nhiệm vụ. Đặt lại trang đầu khi đổi `taskId` để tránh bỏ
    /// qua các mục ở đầu danh sách mới.
    /// </remarks>
    [HttpGet("api/reviewer/pending-items")]
    [Authorize(Roles = "Reviewer")]
    [ProducesResponseType(typeof(PagedResult<PendingItemDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<PendingItemDto>>> PendingItems(
        [FromQuery] string? type, [FromQuery] string? domain, [FromQuery] long? taskId,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
        => Ok(await queue.ListUnifiedPendingAsync(User.GetUserId(), type, domain, taskId, page, pageSize, ct));

    /// <summary>Số câu đang tồn trong hàng đợi — cho Task Manager quyết định chia lô.</summary>
    /// <remarks>
    /// `textQueued`/`textClaimed` là hàng đợi duyệt văn bản thật.
    /// `recordingQueued` là số mục câu còn chờ thu trong các task thu âm đang mở — hàng đợi
    /// ghi âm không còn tồn tại nên `recordingClaimed` luôn 0; giữ trường để FE không gãy.
    ///
    /// Đọc số đang chờ riêng với số đã có người nhận. Khi chia thêm việc văn bản, chỉ dùng phần còn có thể
    /// giao làm cơ sở tính số lượng.
    /// </remarks>
    [SharedRead]
    [HttpGet("api/task-manager/text-queue/stats")]
    [Tags(ApiTags.Tasks)]
    [Authorize(Roles = "TaskManager,Admin")]
    [ProducesResponseType(typeof(TextQueueStatsDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<TextQueueStatsDto>> Stats(CancellationToken ct)
    {
        var text = await queue.GetStatsAsync(QueueStage.TextReview, ct);
        var recordingQueued = await tasks.CountPendingRecordingItemsAsync(ct);

        return Ok(new TextQueueStatsDto(text.Queued, text.Claimed, recordingQueued, 0));
    }

    /// <summary>Chia lô câu chờ duyệt cho một người nhận task (mặc định 100 câu).</summary>
    /// <remarks>
    /// Câu lấy được sẽ gắn `taskId` trong hàng đợi, nên về sau **chỉ người nhận task
    /// đó** lấy được đúng câu đó — không ai trong hàng đợi chung giành được nữa.
    ///
    /// Có thể gọi nhiều lần để chia tiếp cho người khác trong cùng task.
    /// Hết câu thì `claimed` nhỏ hơn `requested`; đó là bình thường, không phải lỗi.
    ///
    /// Kiểm tra khối lượng còn trống và người nhận trước khi xác nhận. Sau khi chia, so sánh danh sách trong
    /// nhiệm vụ với số còn lại ở kho tự do.
    /// </remarks>
    [HttpPost("api/tasks/{id:long}/text-items")]
    [Tags(ApiTags.Tasks)]
    [Authorize(Roles = "TaskManager,Admin")]
    [ProducesResponseType(typeof(AssignTextBatchResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<AssignTextBatchResult>> AssignTextBatch(
        long id, [FromBody] AssignTextBatchRequest request, CancellationToken ct)
        => Ok(await queue.ClaimTextBatchAsync(id, request.UserId, request.Count, ct));
}

/// <summary>
/// Số câu đang tồn trong hàng đợi. Mỗi chặng tách `queued` (chưa ai lấy) và
/// `claimed` (đang có người giữ; hết hạn thì tự quay lại hàng đợi).
/// </summary>
public record TextQueueStatsDto(int TextQueued, int TextClaimed, int RecordingQueued, int RecordingClaimed);

public record AssignTextBatchRequest
{
    /// <summary>Người nhận lô. Phải đang được giao task thì mới chia được.</summary>
    [System.ComponentModel.DataAnnotations.Required]
    public long UserId { get; init; }

    /// <summary>Số câu muốn lấy. Bỏ trống thì dùng <c>text_review.batch_size</c> (mặc định 100).</summary>
    [System.ComponentModel.DataAnnotations.Range(1, 5000)]
    public int? Count { get; init; }
}
