using System.ComponentModel.DataAnnotations;
using CodeSwitchLabel.Api.Infrastructure;
using CodeSwitchLabel.Services.Abstractions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeSwitchLabel.Api.Controllers;

[ApiController]
[Tags(ApiTags.AiReview)]
[Authorize]
public class AiReviewController(IAiReviewService aiReview) : ControllerBase
{
    /// <summary>Máy xử lý mọi bản ghi của một cặp đang cần AI phá thế.</summary>
    /// <remarks>
    /// Máy lấy audio từ kho, gọi ASR chuyển thành chữ,
    /// so với văn bản đáng ra phải đọc và tính tỉ lệ sai từ (WER). Hai kết quả có thể: `approved`
    /// (WER dưới ranh giới) hoặc `rejected` (WER trên ngưỡng, lý do `content_mismatch`).
    /// Trả 409 nếu chưa tới lượt máy hoặc máy đã phán rồi.
    ///
    /// Đối chiếu hai biến thể của cùng cặp. Kiểm tra riêng transcript và văn bản đích của mỗi bản để xác định
    /// bản nào cần nghe lại.
    /// </remarks>
    [HttpPost("api/recordings/{id}/ai-review-pair")]
    [Authorize(Roles = "TaskManager,Admin")]
    [ProducesResponseType(typeof(AiReviewPairResultDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<AiReviewPairResultDto>> AnalyzePair(string id, CancellationToken ct) =>
        Ok(await aiReview.AnalyzePairAsync(id, ct));

    /// <summary>Cho máy bỏ phiếu thứ ba để phá thế hai người duyệt lệch nhau.</summary>
    /// <remarks>
    /// **Máy KHÔNG phải nút bấm lúc nào cũng gọi được.** Luật: hai Reviewer người duyệt trước.
    /// Cùng kết quả thì bản ghi chốt ngay ở lượt 2 và máy không tham gia. Chỉ khi hai người
    /// **lệch nhau** (1 đạt / 1 không đạt) thì máy mới vào làm **phiếu thứ ba**.
    ///
    /// Chưa tới lượt máy thì trả `409 ai_review_not_tiebreak`, và **không gọi ASR** — nên không
    /// tốn tiền cho bản chưa tới lượt.
    ///
    /// Khi đã tới lượt: máy lấy audio từ kho, gọi ASR chuyển thành chữ, so với văn bản đáng ra
    /// phải đọc và tính **tỉ lệ sai từ (WER)**. Tính hai lần — giữ dấu tiếng Việt và bỏ dấu —
    /// rồi phán theo con số nhỏ hơn, vì ASR mất dấu là giới hạn của mô hình chứ không phải lỗi
    /// người đọc.
    ///
    /// Hai kết quả, không có kết quả thứ ba:
    /// - `rejected` — WER từ `ai_review.wer_decision_threshold` trở lên, lý do `content_mismatch`.
    /// - `approved` — WER dưới ranh giới đó.
    ///
    /// Là người phá thế nên máy **luôn phải chọn một bên**: bỏ quyền sẽ để lại bản ghi 1–1 không
    /// ai quyết. Máy chỉ nêu được `content_mismatch`; `background_noise`, `mispronunciation` và
    /// `other` nó không đo được nên không bao giờ tự chọn.
    ///
    /// Phiếu của máy đi qua đúng đường mà người dùng đi, nên vẫn chịu mọi ràng buộc: không duyệt
    /// hai lần, không duyệt bản mình thu. Và vì là lượt thứ ba, **trigger đa số của database chốt
    /// bản ghi ngay** sau phiếu này.
    ///
    /// Dùng khi cần xử lý một bản ghi cụ thể. Đọc quyết định cùng lời giải thích của máy, vì WER riêng lẻ
    /// không thể hiện đầy đủ kết quả phân xử.
    /// </remarks>
    /// <response code="422">Tính năng đang tắt, chưa cấu hình ASR, hoặc ASR gọi không được.</response>
    /// <response code="409">Chưa tới lượt máy (`ai_review_not_tiebreak`), bản ghi không còn chờ duyệt, hoặc máy đã duyệt rồi.</response>
    [HttpPost("api/recordings/{id}/ai-review")]
    [Authorize(Roles = "TaskManager,Admin")]
    [ProducesResponseType(typeof(AiReviewResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<AiReviewResultDto>> Analyze(string id, CancellationToken ct) =>
        Ok(await aiReview.AnalyzeAsync(id, ct));

    /// <summary>Cho máy phá thế một lô bản ghi đang bị hai người duyệt lệch nhau.</summary>
    /// <remarks>
    /// Chỉ lấy những bản còn `pending_review` **đang ở thế 1 đạt / 1 không đạt** mà máy chưa
    /// từng phán, cũ nhất trước. Bản chưa tới lượt máy không nằm trong lô.
    ///
    /// `limit` là **trần bắt buộc**, không phải gợi ý: mỗi bản là một lần gọi ASR có tính phí.
    ///
    /// Một bản lỗi không làm đổ cả lô — nó vào danh sách `skipped` kèm mã lỗi, và vì không ghi
    /// dòng bằng chứng nào nên lượt chạy sau vẫn thử lại được.
    ///
    /// Kiểm tra danh sách pending trước khi chạy. Sau khi xử lý, đối chiếu số bản đã phân tích với phần còn
    /// lại trong hàng đợi, kể cả khi máy không bỏ phiếu.
    /// </remarks>
    [HttpPost("api/ai-review/run")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(AiReviewBatchResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<AiReviewBatchResultDto>> Run(
        [FromQuery][Range(1, 100)] int limit = 10, CancellationToken ct = default) =>
        Ok(await aiReview.RunBatchAsync(limit, ct));

    /// <summary>Hàng đợi các bản ghi đang chờ máy phán.</summary>
    /// <remarks>
    /// ĐÚNG tập bản ghi mà `POST /api/ai-review/run` sẽ xử lý, nhưng chỉ đọc: không gọi
    /// ASR, không ghi phiếu, không tốn gì. Có endpoint này để giao diện dựng được hàng đợi
    /// thay vì gọi bừa vào từng bản rồi bắt `409 ai_review_not_tiebreak`.
    ///
    /// Mỗi dòng kèm sẵn văn bản đáng ra phải đọc và hai lượt duyệt của người đã tạo nên thế
    /// lệch, nên dựng xong bảng chỉ bằng một lần gọi.
    ///
    /// Danh sách rỗng là trạng thái BÌNH THƯỜNG — nghĩa là chưa có bản ghi nào mà hai người
    /// duyệt cho kết quả khác nhau.
    ///
    /// Dùng danh sách này để ước lượng khối lượng xử lý trước khi chạy. Hàng đợi có thể thay đổi khi Reviewer
    /// gửi thêm phiếu.
    /// </remarks>
    [SharedRead]
    [HttpGet("api/ai-review/pending")]
    [Authorize(Roles = "TaskManager,Admin")]
    [ProducesResponseType(typeof(IReadOnlyList<AiReviewPendingDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<AiReviewPendingDto>>> Pending(
        [FromQuery][Range(1, 200)] int limit = 50, CancellationToken ct = default) =>
        Ok(await aiReview.GetPendingAsync(limit, ct));

    /// <summary>Xem bằng chứng máy đã phán cho một bản ghi.</summary>
    /// <remarks>
    /// Trả về kết quả mới nhất đã lưu, gồm transcript ASR, văn bản chuẩn hoá, WER và lời giải thích.
    /// Để giữ quy trình duyệt mù, chỉ hiển thị bằng chứng sau khi người duyệt đã bỏ phiếu.
    ///
    /// Dùng để xem lại bằng chứng của lần phân tích đã lưu. Nếu văn bản hoặc âm thanh đã thay đổi, kiểm tra
    /// thời điểm phân tích trước khi dùng kết quả cũ.
    /// </remarks>
    /// <response code="200">Đã có kết quả phân tích.</response>
    /// <response code="204">Chưa có kết quả. Không đọc nội dung JSON trong trường hợp này.</response>
    [HttpGet("api/recordings/{id}/ai-review")]
    [Authorize(Roles = "Reviewer,TaskManager,Admin")]
    [ProducesResponseType(typeof(AiReviewResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult<AiReviewResultDto>> Latest(string id, CancellationToken ct)
    {
        var latest = await aiReview.GetLatestAsync(id, ct);

        return latest is null ? NoContent() : Ok(latest);
    }
}
