using System.Security.Claims;
using CodeSwitchLabel.Api.Infrastructure;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeSwitchLabel.Api.Controllers;

[ApiController]
[Tags(ApiTags.Reviews)]
[Authorize]
public class ReviewsController(IReviewService reviewService, IReviewerStatsService statsService) : ControllerBase
{
    /// <summary>Checklist duyệt hiện hành và các ngưỡng audio đang cấu hình.</summary>
    /// <remarks>
    /// Reviewer dùng các tiêu chí và ngưỡng này để kiểm tra bản ghi trước khi gửi quyết định duyệt.
    ///
    /// Tải phiên bản đang dùng trước khi nghe. Phân biệt các ngưỡng máy có thể kiểm tra với các tiêu chí cần
    /// người duyệt trực tiếp đánh giá.
    /// </remarks>
    [SharedRead]
    [HttpGet("api/reviewer/review-checklist")]
    [Authorize(Roles = "Reviewer")]
    [ProducesResponseType(typeof(ReviewChecklistDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ReviewChecklistDto>> Checklist(CancellationToken ct)
        => Ok(await reviewService.GetChecklistAsync(ct));

    /// <summary>Lấy bản ghi tiếp theo cần duyệt.</summary>
    /// <remarks>
    /// Mỗi người chỉ duyệt một lần và không thấy phiếu của người khác. Với cấu hình mặc định,
    /// hai phiếu cùng kết luận sẽ chốt bản ghi. Chỉ cần lượt thứ ba khi hai phiếu đầu trái nhau.
    ///
    /// Kèm sẵn câu cần đối chiếu (`scriptText` đã bỏ nhãn, `scriptTagged` còn nhãn để tô màu),
    /// thời lượng và link nghe tạm.
    ///
    /// Task duyệt ghép với ghi âm luôn lấy ngẫu nhiên và bỏ qua speakerId.
    /// Hàng chờ khác vẫn hỗ trợ speakerId và random.
    /// Truyền `taskId` thì chỉ nhận bản đang chờ trong task đó.
    ///
    /// Endpoint này **không giữ chỗ** — hai Reviewer có thể nhận cùng một bản. Người bấm duyệt sau
    /// nhận 409 và chỉ việc gọi lại để lấy bản khác.
    ///
    /// Sau khi nhận bản, lưu `recordingId` cùng vòng duyệt để gửi đúng quyết định. Muốn mở lại một mục đã
    /// chọn, truy vấn theo ID thay vì liên tục gọi next.
    /// </remarks>
    [HttpGet("api/reviewer/recordings/next")]
    [Authorize(Roles = "Reviewer")]
    [ProducesResponseType(typeof(NextReviewDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<NextReviewDto>> Next(
        [FromQuery] long? taskId,
        [FromQuery] long? speakerId,
        [FromQuery] bool random = false,
        CancellationToken ct = default)
    {
        var next = await reviewService.GetNextAsync(User.GetUserId(), taskId, speakerId, random, ct);
        return next is null ? NoContent() : Ok(next);
    }

    /// <summary>Danh sách bản ghi trong một task duyệt được giao cho mình.</summary>
    /// <remarks>
    /// Dùng cho màn hình "task duyệt của tôi": thấy cả task một lượt thay vì bấm `next` từng bản.
    ///
    /// **Một dòng là MỘT BẢN GHI, không phải một cặp câu.** Mỗi cặp câu có hai bản thu — bản đọc
    /// câu chen tiếng Anh (`CodeSwitching`) và bản đọc câu thuần Việt tương đương
    /// (`PureVietnamese`) — nên một cặp câu cho ra **hai dòng** cùng `scriptId`, khác
    /// `sentenceVariant`, `scriptText` và `durationSec`. Đó không phải dòng trùng: hai bản là hai
    /// file âm thanh riêng, mỗi bản cần đủ `roundsRequired` lượt duyệt của riêng nó, và duyệt là
    /// gọi `POST /api/reviewer/recordings/{id}/review` cho TỪNG bản.
    ///
    /// **Mặc định mỗi CẶP CÂU một dòng** (`groupBy=pair`), phân trang theo cặp. `sibling` mang
    /// đủ trạng thái riêng của bản còn lại (`status`, `reviewsDone`, `myReviewDone`, `blocker`,
    /// `canReview`), nên một dòng vẽ được cả thẻ. Dòng trả về là bản **đang cần tay bạn**:
    /// ưu tiên bản bấm duyệt được ngay, rồi tới bản còn chờ duyệt.
    ///
    /// Duyệt vẫn là `POST /api/recordings/{id}/reviews` cho TỪNG bản — một cặp hai lần gọi,
    /// một lần cho `recordingId` của dòng, một lần cho `sibling.recordingId`.
    ///
    /// `?groupBy=recording` trả lại hình dạng cũ: mỗi bản thu một dòng, nên một cặp ra hai dòng.
    ///
    /// Khi đủ chỉ tiêu, người duyệt chỉ được hoàn tất cặp đang làm hoặc phân xử bất đồng.
    /// Cặp giao cho người khác và nhiệm vụ đã huỷ có `canReview: false` và
    /// nộp duyệt trả 403 `task_not_reviewable`.
    ///
    /// **Giữ nguyên luật duyệt mù** — không trả quyết định của ai. Mỗi bản chỉ cho biết đã có mấy
    /// lượt trên tổng số cần có (`reviewsDone`/`roundsRequired`), và bản thân bạn đã duyệt chưa
    /// (`myReviewDone`). Biết "2/3 lượt" không cho biết hai lượt kia đạt hay trượt.
    ///
    /// `canReview` cho biết bấm vào duyệt được ngay hay không, `blocker` nói vì sao không:
    /// `OwnRecording`, `AlreadyReviewedByMe`, `NotPendingReview`, `RoundsFull`.
    ///
    /// Mặc định trả cả task; đặt `onlyReviewable=true` để chỉ còn những bản duyệt được.
    /// Bấm vào một bản thì gọi `GET /api/reviewer/recordings/{id}` để lấy câu và link nghe.
    ///
    /// **`onlyReviewable=true` ẩn luôn bản ghi đang hoà 1–1 chờ máy duyệt.** Từ khi bật
    /// `ai_review.auto_enabled`, vòng ba của một thế hoà thuộc về máy, nên mời người vào đó là
    /// mời họ làm một việc mà một phút sau máy cũng làm. Chỉ ẩn khi máy THỰC SỰ đang làm được:
    /// cả `ai_review.enabled` lẫn `ai_review.auto_enabled` đều bật, và thế hoà đó còn trong hạn
    /// máy xử lý. Tắt công tắc, nhà cung cấp nhận dạng chết, hay máy bỏ cuộc sau mấy lần thử thì
    /// bản ghi **hiện lại** cho người — không có bản nào bị kẹt giữa hai bên.
    ///
    /// `GET .../recordings/next` ẩn đúng những bản này, nên nút "bản tiếp theo" không bao giờ
    /// phát ra thứ danh sách vừa giấu đi.
    ///
    /// `?sort=` nhận `recordedAt`, `status`, `reviewCount`, `scriptId`. Bỏ trống `sort`
    /// thì ra bản gần đủ lượt duyệt trước — cùng thứ tự với `GET .../recordings/next`.
    ///
    /// Chọn bản từ danh sách của đúng phân công. Mở nội dung duyệt theo `recordingId` để nghe và lấy thông
    /// tin hiện hành trước khi bỏ phiếu.
    /// </remarks>
    [HttpGet("api/reviewer/tasks/{taskId:long}/recordings")]
    [Authorize(Roles = "Reviewer")]
    [ProducesResponseType(typeof(PagedResult<TaskReviewItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedResult<TaskReviewItemDto>>> TaskRecordings(
        long taskId, [FromQuery] TaskReviewQuery query, CancellationToken ct)
        => Ok(await reviewService.GetTaskRecordingsAsync(taskId, User.GetUserId(), query, ct));

    /// <summary>Lấy thông tin tổng quát và toàn bộ mục của task duyệt được giao cho mình.</summary>
    /// <remarks>
    /// Truyền mã task để mở chi tiết phân công. Trả 403 nếu Reviewer hiện tại không được giao task đó.
    ///
    /// Dùng khi cần kiểm tra nhiệm vụ cụ thể từ danh sách cá nhân. Nếu mất quyền truy cập, tải lại danh sách
    /// nhiệm vụ để kiểm tra phân công mới nhất.
    /// </remarks>
    [HttpGet("api/reviewer/tasks/{taskId:long}")]
    [Authorize(Roles = "Reviewer")]
    [ProducesResponseType(typeof(TaskDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<TaskDetailDto>> TaskDetail(long taskId, CancellationToken ct)
        => Ok(await reviewService.GetTaskAsync(taskId, User.GetUserId(), ct));

    /// <summary>Liệt kê các task đang được giao cho reviewer hiện tại, gồm Review, Contribution và Video.</summary>
    /// <remarks>
    /// Trả danh sách task đang hoạt động cùng tiến độ của Reviewer trong từng task.
    ///
    /// Lấy `taskId` từ dòng đang làm để mở chi tiết hoặc danh sách bản ghi của nhiệm vụ. So sánh tiến độ
    /// trong từng nhiệm vụ riêng biệt.
    /// </remarks>
    [HttpGet("api/reviewer/tasks")]
    [Authorize(Roles = "Reviewer")]
    [ProducesResponseType(typeof(IReadOnlyList<ReviewTaskProgressDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ReviewTaskProgressDto>>> MyTasks(CancellationToken ct)
        => Ok((await reviewService.GetProgressAsync(User.GetUserId(), ct)).ActiveTasks);

    /// <summary>Mở một bản ghi cụ thể để duyệt.</summary>
    /// <remarks>
    /// Trả đúng dữ liệu như `GET /api/reviewer/recordings/next`, nhưng cho bản **bạn tự chọn**
    /// từ danh sách của task. Điều kiện cũng y như vậy, và lỗi trả về mã giống lúc nộp duyệt:
    ///
    /// - **403 `self_review_forbidden`** — bản ghi do chính bạn thu.
    /// - **409 `already_reviewed`** — bạn đã duyệt bản này.
    /// - **409 `recording_not_reviewable`** — bản ghi không còn chờ duyệt.
    /// - **409 `no_more_rounds`** — đã đủ số lượt.
    ///
    /// Đường `next` là một segment cố định nên không đụng vào `{id}` ở đây.
    ///
    /// Dùng khi quay lại từ danh sách nhiệm vụ hoặc khi tải lại trang. Nếu bản không còn đủ điều kiện, làm
    /// mới danh sách trước khi chọn mục kế tiếp.
    /// </remarks>
    [HttpGet("api/reviewer/recordings/{id}")]
    [Authorize(Roles = "Reviewer")]
    [ProducesResponseType(typeof(NextReviewDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<NextReviewDto>> ForReview(string id, CancellationToken ct)
        => Ok(await reviewService.GetForReviewAsync(id, User.GetUserId(), ct));

    /// <summary>Duyệt đạt hoặc từ chối một bản ghi.</summary>
    /// <remarks>
    /// Gửi kèm `checklistVersion` và `checklistResults` từ `GET /api/reviewer/review-checklist`;
    /// phải có kết quả cho mọi tiêu chí. Duyệt đạt cần tất cả đạt; từ chối cần ít nhất một mục không đạt.
    /// Từ chối thì **bắt buộc ít nhất một** mã lý do lấy từ `GET /api/rejection-reasons`;
    /// duyệt đạt thì không được kèm lý do.
    ///
    /// Không được duyệt bản ghi do chính mình thu, và mỗi người chỉ duyệt một bản **một lần**.
    ///
    /// **expectedRound là bắt buộc** — chép nguyên trường `round` nhận được từ GET next.
    /// Nếu trong lúc bạn đang nghe có người khác duyệt xong vòng đó, server trả **409 round_changed**.
    ///
    /// Dùng `isFinal` để biết bản ghi đã chốt hay chưa. Đọc `recordingStatus` khi
    /// `isFinal` là true, kể cả khi chưa đến lượt cuối theo cấu hình.
    ///
    /// Kiểm tra bản ghi và vòng duyệt ngay trước khi gửi. Khi kết nối bị ngắt sau khi gửi, tra lịch sử của
    /// bản đó trước khi thử lại để tránh bỏ phiếu trùng.
    /// </remarks>
    [HttpPost("api/recordings/{id}/reviews")]
    [Authorize(Roles = "Reviewer")]
    [ProducesResponseType(typeof(SubmitReviewResult), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<SubmitReviewResult>> Submit(
        string id, [FromBody] SubmitReviewRequest request, CancellationToken ct)
    {
        var result = await reviewService.SubmitAsync(id, User.GetUserId(), request, ct);
        return Created($"/api/recordings/{id}/reviews", result);
    }

    /// <summary>Lịch sử duyệt của một bản ghi.</summary>
    /// <remarks>
    /// Mỗi vai thấy tới đâu:
    ///
    /// - **Admin, Task Manager** — thấy toàn bộ.
    /// - **Reviewer** — bản đã chốt thì thấy toàn bộ; bản còn đang duyệt thì chỉ thấy lượt của chính mình,
    ///   để không ai xem trộm ý kiến người khác trước khi tự quyết định.
    /// - **Speaker** — chỉ bản của mình, chỉ sau khi đã chốt, và không thấy ai là người duyệt.
    ///
    /// Dùng khi cần kiểm tra một bản cụ thể đã có quyết định nào trong phạm vi được xem. Đối chiếu vòng duyệt
    /// và thời điểm thay vì chỉ so sánh tên người duyệt.
    /// </remarks>
    [HttpGet("api/recordings/{id}/reviews")]
    [ProducesResponseType(typeof(IReadOnlyList<ReviewDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<ReviewDto>>> History(string id, CancellationToken ct)
        => Ok(await reviewService.GetHistoryAsync(id, User.GetUserId(), ViewerRoleOf(User), ct));

    /// <summary>Tiến độ duyệt của chính mình.</summary>
    /// <remarks>
    /// Số đã duyệt, chỉ tiêu, phần trăm và thời gian còn lại cho từng task chưa quá hạn,
    /// gồm task duyệt câu, đóng góp và video. Video chỉ tăng tiến độ khi đã xong cả transcript lẫn nhãn.
    ///
    /// Đối chiếu phần đã hoàn thành với hạn của từng nhiệm vụ. Khi một nhiệm vụ biến mất khỏi bảng tiến độ,
    /// kiểm tra hạn và trạng thái phân công.
    /// </remarks>
    [HttpGet("api/reviewer/progress")]
    [Tags(ApiTags.ReviewerReports)]
    [Authorize(Roles = "Reviewer")]
    [ProducesResponseType(typeof(ReviewerProgressDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ReviewerProgressDto>> Progress(CancellationToken ct)
        => Ok(await reviewService.GetProgressAsync(User.GetUserId(), ct));

    /// <summary>Đếm lượt duyệt đạt và lượt từ chối của Reviewer hiện tại.</summary>
    /// <remarks>
    /// Thống kê dựa trên các quyết định duyệt bản ghi do tài khoản đang đăng nhập thực hiện.
    ///
    /// Dùng làm mốc tổng hợp cho báo cáo cá nhân. Khi đối chiếu với lịch sử theo cặp, lưu ý một cặp có thể
    /// phát sinh nhiều quyết định riêng.
    /// </remarks>
    [HttpGet("api/reviewer/stats/totals")]
    [Tags(ApiTags.ReviewerReports)]
    [Authorize(Roles = "Reviewer")]
    [ProducesResponseType(typeof(ReviewerTotalsDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ReviewerTotalsDto>> Totals(CancellationToken ct)
        => Ok(await statsService.GetTotalsAsync(User.GetUserId(), ct));

    /// <summary>Lý do từ chối tôi dùng nhiều nhất, kèm tỉ lệ.</summary>
    /// <remarks>
    /// Gộp các lý do theo nhóm và tính phần trăm trên tổng số lần Reviewer chọn lý do từ chối.
    ///
    /// Đọc tỷ trọng theo số lần chọn lý do. Khi một phiếu có nhiều lý do, từng lựa chọn đóng góp riêng vào
    /// phân bố.
    /// </remarks>
    [HttpGet("api/reviewer/stats/reject-reasons")]
    [Tags(ApiTags.ReviewerReports)]
    [Authorize(Roles = "Reviewer")]
    [ProducesResponseType(typeof(IEnumerable<RejectReasonStatDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IEnumerable<RejectReasonStatDto>>> RejectReasons(CancellationToken ct)
        => Ok(await statsService.GetRejectReasonsAsync(User.GetUserId(), ct));

    /// <summary>Các câu tôi từ chối nhiều nhất.</summary>
    /// <remarks>
    /// Xếp theo số lượt từ chối của Reviewer hiện tại và kèm thống kê lý do theo nhóm. `limit` mặc định là 8, giới hạn từ 1 đến 20.
    ///
    /// Dùng `scriptId` để mở lại đúng câu và đối chiếu những lỗi lặp lại. Xem thêm nhóm lý do trước khi kết
    /// luận văn bản nguồn có vấn đề.
    /// </remarks>
    [HttpGet("api/reviewer/stats/top-rejected-sentences")]
    [Tags(ApiTags.ReviewerReports)]
    [Authorize(Roles = "Reviewer")]
    [ProducesResponseType(typeof(IEnumerable<TopRejectedSentenceDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IEnumerable<TopRejectedSentenceDto>>> TopRejectedSentences(
        [FromQuery] int limit = 8, CancellationToken ct = default)
        => Ok(await statsService.GetTopRejectedSentencesAsync(User.GetUserId(), limit, ct));

    /// <summary>Các người đọc có bản ghi tôi từ chối nhiều nhất.</summary>
    /// <remarks>
    /// Xếp Speaker theo số lượt từ chối của Reviewer hiện tại và kèm thống kê lý do theo nhóm. `limit` mặc định là 8, giới hạn từ 1 đến 20.
    ///
    /// So sánh số lượt từ chối với tổng khối lượng đã duyệt của từng Speaker. Thứ hạng theo số lượt không thể
    /// thay thế tỷ lệ trên tổng số bản nộp.
    /// </remarks>
    [HttpGet("api/reviewer/stats/top-rejected-speakers")]
    [Tags(ApiTags.ReviewerReports)]
    [Authorize(Roles = "Reviewer")]
    [ProducesResponseType(typeof(IEnumerable<TopRejectedSpeakerDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IEnumerable<TopRejectedSpeakerDto>>> TopRejectedSpeakers(
        [FromQuery] int limit = 8, CancellationToken ct = default)
        => Ok(await statsService.GetTopRejectedSpeakersAsync(User.GetUserId(), limit, ct));

    /// <summary>Lịch sử duyệt bản ghi của chính mình.</summary>
    /// <remarks>
    /// Mỗi dòng là MỘT CẶP bản ghi, giống lịch sử ghi âm của Speaker: kèm cả hai câu
    /// (`csText`/`viText`, vẫn giữ nhãn [vi]/[en]), link nghe tạm của cả hai bản
    /// (`csAudioUrl`/`viAudioUrl`), và `reviews` gom từ hai bản nhưng CHỈ hiện khi bản đã
    /// chốt — luật duyệt mù; quyết định của chính bạn luôn có ở `myDecision`.
    ///
    /// `status` lọc theo trạng thái của bản ghi MÌNH ĐÃ DUYỆT; `recordingStatus` trả về là
    /// trạng thái của CẶP (gộp hai bản).
    ///
    /// `?sort=` nhận `reviewedAt`, `decision`, `scriptId` — trạng thái của cặp
    /// không sắp xếp được vì phải tính sau khi cắt trang.
    ///
    /// Dùng mã bản ghi của từng biến thể để truy vết phiếu tương ứng. Khi so sánh với thống kê theo lượt, giữ
    /// riêng số cặp và số quyết định.
    /// </remarks>
    [HttpGet("api/reviewer/history/recordings")]
    [Tags(ApiTags.ReviewerReports)]
    [Authorize(Roles = "Admin,Reviewer")]
    [ProducesResponseType(typeof(PagedResult<ReviewerHistoryItemDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<ReviewerHistoryItemDto>>> History(
        [FromQuery] ReviewerHistoryQuery query, CancellationToken ct)
        => Ok(await statsService.GetHistoryAsync(User.GetUserId(), query, ct));

    /// <summary>Lịch sử duyệt câu của chính mình.</summary>
    /// <remarks>
    /// Mỗi dòng là một lượt duyệt câu của chính bạn — mỗi câu đề xuất chỉ đi qua MỘT lượt duyệt,
    /// nên mỗi câu có tối đa một dòng. Kèm từ tiếng Anh - nghĩa tiếng Việt (`alignment`), người
    /// gửi câu (`speakerId`/`speakerName`), và khi lượt đó là Từ chối thì có `reason` (mô tả lỗi)
    /// cùng `comment`.
    ///
    /// `?sort=` nhận `reviewedAt`, `action`, `status`, `domain`.
    ///
    /// Dùng mã câu để tra lại nội dung đã xử lý. Khi kiểm tra quyết định có chỉnh sửa, đối chiếu văn bản cuối
    /// cùng với phần đóng góp ban đầu.
    /// </remarks>
    [HttpGet("api/reviewer/history/contributions")]
    [Tags(ApiTags.ReviewerReports)]
    [Authorize(Roles = "Reviewer")]
    [ProducesResponseType(typeof(PagedResult<ReviewerScriptHistoryItemDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<ReviewerScriptHistoryItemDto>>> ScriptHistory(
        [FromQuery] ReviewerScriptHistoryQuery query, CancellationToken ct)
        => Ok(await statsService.GetScriptHistoryAsync(User.GetUserId(), query, ct));

    private static ViewerRole ViewerRoleOf(ClaimsPrincipal user) =>
        user.IsInRole("Admin") || user.IsInRole("TaskManager") ? ViewerRole.Manager
        : user.IsInRole("Reviewer") ? ViewerRole.Reviewer
        : ViewerRole.Speaker;
}
