using CodeSwitchLabel.Api.Infrastructure;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeSwitchLabel.Api.Controllers;

/// <summary>Luồng làm việc của Speaker.</summary>
[ApiController]
[Route("api/speaker")]
[Tags(ApiTags.Speaker)]
[Authorize(Roles = "Speaker")]
public class SpeakerController(
    IScriptAssignmentService assignmentService,
    IScriptService scriptService,
    IScriptProposalService proposalService,
    ITaskService taskService,
    ISpeakerRoundsService roundsService) : ControllerBase
{
    /// <summary>Gói câu cố định đã ghim cho Speaker trong một task thu âm.</summary>
    /// <remarks>
    /// Trả **toàn bộ** câu trong gói (thường 100–200 câu), không phân trang, kèm trạng thái
    /// từng câu: `pending`, `recorded`, `skipped`, `reported` và trạng thái từng biến thể.
    /// Dùng cho màn hình danh sách để Speaker tự chọn câu, thu lại hoặc báo lỗi.
    ///
    /// Bản thu chỉ trả `recordingId`; gọi `GET /api/recordings/{id}/audio-url` khi cần nghe.
    /// Task không được giao cho người gọi trả **403**.
    ///
    /// Dùng làm danh sách làm việc khi mở nhiệm vụ. Giữ `taskId` của gói cùng `scriptId` khi nộp âm thanh để
    /// tiến độ được tính đúng phân công.
    /// </remarks>
    [HttpGet("tasks/{taskId:long}/scripts")]
    [ProducesResponseType(typeof(SpeakerTaskScriptListDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<SpeakerTaskScriptListDto>> Package(
        long taskId, CancellationToken ct)
        => Ok(await assignmentService.GetPackageAsync(User.GetUserId(), taskId, ct));

    /// <summary>Đặt hoặc gỡ cờ kiểm tra phát âm của riêng Speaker trong gói.</summary>
    /// <remarks>
    /// Gửi giá trị JSON `true` để đánh dấu câu cần kiểm tra lại phát âm, hoặc `false` để gỡ cờ. Thành công trả 204.
    ///
    /// Cờ áp dụng cho câu trong gói của người đang đăng nhập. Sau phản hồi thành công, tải lại gói để kiểm
    /// tra `pronunciationFlagged` của câu đó.
    /// </remarks>
    [HttpPut("tasks/{taskId:long}/scripts/{scriptId}/pronunciation-flag")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> SetPronunciationFlag(
        long taskId, string scriptId, [FromBody] bool flagged, CancellationToken ct)
    {
        await assignmentService.SetPronunciationFlagAsync(User.GetUserId(), taskId, scriptId, flagged, ct);
        return NoContent();
    }

    /// <summary>Bỏ qua một câu trong gói cố định.</summary>
    /// <remarks>
    /// Câu vẫn nằm trong gói với trạng thái `skipped` và thu lại được bất cứ lúc nào.
    /// Bỏ qua lặp lại là idempotent. Câu đã thu đủ trả **409**, câu đang chờ Reviewer xử lý
    /// báo lỗi trả **409**.
    ///
    /// Chọn khi cần để lại một câu trong gói và tiếp tục làm các câu khác. Khi quay lại, tìm theo `scriptId`
    /// để thu nốt biến thể còn thiếu.
    /// </remarks>
    [HttpPost("tasks/{taskId:long}/scripts/{scriptId}/skip")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SkipInPackage(
        long taskId, string scriptId, CancellationToken ct)
    {
        await assignmentService.SkipAsync(User.GetUserId(), scriptId, taskId, ct);
        return NoContent();
    }

    /// <summary>Lấy cặp câu tiếp theo để thu âm — wrapper tương thích của gói câu cố định.</summary>
    /// <remarks>
    /// Không còn hàng đợi hay giữ chỗ: trả câu `pending` đầu tiên trong gói của task,
    /// hết câu chưa thu thì trả câu `skipped` đầu tiên. Mỗi cặp câu cần **hai bản ghi**:
    /// một bản đọc câu chen tiếng Anh (cs) và một bản đọc câu thuần Việt (vi);
    /// `remainingVariants` cho biết bạn còn nợ bản nào.
    ///
    /// Truyền `taskId` để lấy câu trong gói của task đó; task không được giao cho bạn trả
    /// **403**. Không truyền `taskId` trả **204** vì không còn hàng đợi chung.
    ///
    /// Dựa vào `remainingVariants` để chọn bản cần thu tiếp. Nếu cần chủ động chọn một câu cụ thể, đọc toàn
    /// bộ gói theo `taskId`.
    /// </remarks>
    [HttpGet("scripts/next")]
    [ProducesResponseType(typeof(NextScriptDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<NextScriptDto>> Next(
        [FromQuery] long? taskId, [FromQuery] string[]? exclude, CancellationToken ct)
    {
        // Nhận cả `?exclude=a&exclude=b` lẫn `?exclude=a,b`; chặn trên 100 để URL không dài vô hạn.
        var excluded = (exclude ?? [])
            .SelectMany(value => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Distinct(StringComparer.Ordinal)
            .Take(100)
            .ToArray();

        var next = await assignmentService.GetNextAsync(User.GetUserId(), taskId, excluded, ct);
        return next is null ? NoContent() : Ok(next);
    }

    /// <summary>Bỏ qua câu đang hiển thị và lấy câu kế tiếp — wrapper tương thích.</summary>
    /// <remarks>
    /// Đánh dấu câu trong gói là `skipped` rồi trả câu kế tiếp. Câu vẫn thuộc gói của
    /// Speaker và thu lại được sau này. **204 No Content** nghĩa là đã hết câu phù hợp.
    ///
    /// Dùng khi muốn chuyển ngay sang câu kế tiếp. Giữ mã câu vừa bỏ qua để có thể mở lại từ gói mà không làm
    /// mất tiến độ các câu khác.
    /// </remarks>
    [HttpPost("scripts/{scriptId}/skip")]
    [ProducesResponseType(typeof(NextScriptDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<NextScriptDto>> Skip(
        string scriptId, [FromQuery] long? taskId, CancellationToken ct)
    {
        var next = await assignmentService.SkipAsync(User.GetUserId(), scriptId, taskId, ct);
        return next is null ? NoContent() : Ok(next);
    }

    /// <summary>Đóng góp một cặp câu mới.</summary>
    /// <remarks>
    /// Gửi cặp đã gắn nhãn (`csContent`/`viContent`/`alignment`) hoặc cặp thô
    /// (`csRaw`/`viRaw`); với cặp thô, backend tự gán nhãn và bỏ qua `alignment` gửi kèm.
    /// Câu đóng góp nằm ở trạng thái chờ duyệt nội dung.
    ///
    /// Thấy câu được giao không tự nhiên hay sai chính tả thì dùng
    /// `POST /api/speaker/scripts/{scriptId}/proposals` để báo lỗi hoặc đề xuất bản sửa,
    /// thay vì bỏ qua. Đường duyệt nội dung `POST /api/scripts/{id}/review` chỉ dành cho
    /// Admin và Reviewer.
    ///
    /// Chọn một cách nhập phù hợp với dữ liệu đang có. Kiểm tra câu đóng góp trong lịch sử của tài khoản và
    /// chờ kết quả duyệt văn bản.
    /// </remarks>
    [HttpPost("scripts/contribute")]
    [ProducesResponseType(typeof(ScriptDetailDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<ScriptDetailDto>> Contribute(
        [FromBody] CreateScriptRequest request, CancellationToken ct)
    {
        var created = await scriptService.ContributeAsync(request, User.GetUserId(), ct);

        return CreatedAtAction(nameof(ScriptsController.Get), "Scripts",
            new { id = created.ScriptId }, created);
    }

    /// <summary>Đóng góp cặp câu mới hoặc báo lỗi cặp câu đã có — endpoint thống nhất.</summary>
    /// <remarks>
    /// - `type = contribution`: gửi `csContent`, `viContent`, `domain` (bắt buộc), tùy chọn `alignment`, `taskId`, `comment`.
    ///   Tạo câu mới ở trạng thái chờ duyệt nội dung, giống `POST /api/scripts/contribute`.
    /// - `type = report`: gửi `scriptId`, `errorReasonCode` (bắt buộc), tùy chọn `comment`, `taskId`.
    ///   `taskId` ghi nhận một lần hoàn thành quota của mục câu đang được giao trong task.
    ///   Gửi đề xuất báo lỗi cho câu đã duyệt, giống `POST /api/speaker/scripts/{scriptId}/proposals` với kind = Report.
    ///
    /// Chọn type theo mục tiêu của lần gửi. Với câu mới, lưu mã câu để tra lịch sử đóng góp. Với yêu cầu sửa
    /// câu cũ, theo dõi lịch sử đề xuất.
    /// </remarks>
    [HttpPost("scripts/submit")]
    [ProducesResponseType(typeof(UnifiedContributionResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<UnifiedContributionResult>> Submit(
        [FromBody] ContributeOrReportRequest request, CancellationToken ct)
    {
        var result = string.Equals(request.Type, "report", StringComparison.OrdinalIgnoreCase)
            ? await proposalService.CreateUnifiedAsync(request, User.GetUserId(), ct)
            : await scriptService.CreateUnifiedAsync(request, User.GetUserId(), ct);
        return Ok(result);
    }

    /// <summary>Gửi đề xuất cho một câu đã duyệt: báo lỗi (Report) hoặc kèm bản sửa (Edit).</summary>
    /// <remarks>
    /// Đề xuất chờ Reviewer xử lý trong script_proposal và tạm chặn nộp bản ghi cho câu này.
    ///
    /// Chỉ áp dụng cho câu **đã duyệt nội dung** và **chưa có bản ghi âm nào** — sửa nội
    /// dung của câu đã thu sẽ làm transcript của bản ghi cũ không khớp với âm thanh.
    /// Mỗi câu tối đa **một đề xuất chờ**.
    ///
    /// - `Report`: bắt buộc gửi `errorReasonCode` (lấy từ `GET /api/script-error-reasons`).
    ///   Có thể gửi `taskId` để tính báo cáo vào quota của mục trong task thu âm.
    /// - `Edit`: bắt buộc gửi đủ `proposedCsContent` + `proposedViContent` (sửa là sửa cả
    ///   cặp); số từ tiếng Anh và quan hệ Anh–Việt phải giữ nguyên như câu gốc.
    ///
    /// Đối chiếu bản gốc trước khi đề nghị sửa. Sau khi Reviewer xử lý, tải lại cặp câu để thu theo văn bản
    /// đã chốt.
    /// </remarks>
    [HttpPost("scripts/{scriptId}/proposals")]
    [ProducesResponseType(typeof(ProposalCreatedDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<ProposalCreatedDto>> CreateProposal(
        string scriptId, [FromBody] CreateProposalRequest request, CancellationToken ct)
        => Ok(await proposalService.CreateAsync(scriptId, User.GetUserId(), request, ct));

    /// <summary>Tiến độ thu âm và đóng góp chưa quá hạn của chính mình.</summary>
    /// <remarks>
    /// Tổng số bản đã nộp, số bản được duyệt đạt, và từng task thu âm/đóng góp chưa quá hạn. Mỗi task có
    /// `taskTitle` (tên nhiệm vụ, cùng nghĩa với `taskTitle` ở `GET /api/speaker/recordings/history`)
    /// cùng `description` và `waveName` — tên nhiệm vụ không phụ thuộc vào việc task có thuộc đợt hay không.
    /// Chỉ tiêu task thu âm đếm theo **cặp câu**: một cặp chỉ tính là xong khi **cả hai** bản
    /// cs và vi đều được duyệt đạt.
    ///
    /// Đối chiếu số đã nộp với số đạt để phân biệt khối lượng đã làm và kết quả đã được duyệt. Mở từng gói để
    /// xem câu còn thiếu.
    /// </remarks>
    [HttpGet("progress")]
    [ProducesResponseType(typeof(SpeakerProgressDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<SpeakerProgressDto>> Progress(CancellationToken ct)
        => Ok(await taskService.GetSpeakerProgressAsync(User.GetUserId(), ct));

    /// <summary>Đợt đang tham gia của chính mình. 204 = chưa tham gia đợt nào.</summary>
    /// <remarks>
    /// <c>target</c> là chỉ tiêu RIÊNG của người gọi — tổng quota trên các lượt giao task thu âm
    /// trong đợt, không phải chỉ tiêu cả đợt. <c>submitted</c> là số bản đã nộp thật và
    /// có thể vượt <c>target</c>.
    ///
    /// Dùng chỉ tiêu cá nhân khi hiển thị tiến độ của Speaker. Nếu có nhiều lượt giao trong đợt, đối chiếu
    /// từng nhiệm vụ trước khi xác định phần còn phải làm.
    /// </remarks>
    [HttpGet("rounds/current")]
    [Tags(ApiTags.Rounds)]
    [ProducesResponseType(typeof(SpeakerRoundDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult<SpeakerRoundDto>> CurrentRound(CancellationToken ct)
    {
        var round = await roundsService.GetCurrentAsync(User.GetUserId(), ct);
        return round is null ? NoContent() : Ok(round);
    }

    /// <summary>Các đợt đang mở đăng ký.</summary>
    /// <remarks>
    /// Trả tối đa ba đợt ở trạng thái `Open` gần đây nhất, kèm cờ cho biết Speaker hiện tại đã đăng ký hay chưa.
    ///
    /// Kiểm tra cờ đăng ký của người hiện tại và mốc mở đăng ký trước khi bật thao tác tham gia. Dùng
    /// `waveId` của đúng dòng được chọn.
    /// </remarks>
    [HttpGet("rounds/upcoming")]
    [Tags(ApiTags.Rounds)]
    [ProducesResponseType(typeof(IEnumerable<UpcomingRoundDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IEnumerable<UpcomingRoundDto>>> UpcomingRounds(CancellationToken ct)
        => Ok(await roundsService.GetUpcomingAsync(User.GetUserId(), ct));

    /// <summary>Xếp hạng Speaker trong đợt theo số bản ghi đã nộp.</summary>
    /// <remarks>
    /// Bảng xếp hạng loại các bản trượt kiểm tra tự động. Mỗi dòng có `targetQty` là chỉ tiêu riêng
    /// và `submittedCapped` là số bản đã nộp tính theo chỉ tiêu. `top` mặc định là 5, giới hạn từ 1 đến 50.
    ///
    /// So sánh kết quả trong cùng `waveId`. Đọc chỉ tiêu trên từng dòng để tránh áp một mức mục tiêu chung
    /// cho tất cả người đọc.
    /// </remarks>
    [HttpGet("rounds/{waveId:long}/leaderboard")]
    [Tags(ApiTags.Rounds)]
    [ProducesResponseType(typeof(LeaderboardDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<LeaderboardDto>> Leaderboard(
        long waveId, [FromQuery] int top = 5, CancellationToken ct = default)
        => Ok(await roundsService.GetLeaderboardAsync(waveId, User.GetUserId(), top, ct));

    /// <summary>Đăng ký tham gia một đợt.</summary>
    /// <remarks>
    /// Ghi nhận đăng ký của Speaker hiện tại và trả thông tin đợt. Trả 404 nếu đợt không tồn tại hoặc 409 nếu Speaker đã đăng ký.
    ///
    /// Sau khi nhận thông tin đợt, làm mới danh sách đăng ký để hiển thị trạng thái mới. Tra nhiệm vụ được
    /// giao riêng trước khi bắt đầu thu.
    /// </remarks>
    [HttpPost("rounds/{waveId:long}/register")]
    [Tags(ApiTags.Rounds)]
    [ProducesResponseType(typeof(SpeakerRoundDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<SpeakerRoundDto>> Register(long waveId, CancellationToken ct)
        => Ok(await roundsService.RegisterAsync(waveId, User.GetUserId(), ct));

    /// <summary>Huỷ đăng ký một đợt.</summary>
    /// <remarks>
    /// Xóa đăng ký của Speaker hiện tại trong đợt. Thành công trả 204. Trả 404 nếu Speaker chưa đăng ký đợt đó.
    ///
    /// Khi thành công, cập nhật trạng thái đăng ký trên giao diện mà không đọc JSON từ phản hồi. Nếu nhận
    /// 404, kiểm tra lại đợt và lượt đăng ký đang có.
    /// </remarks>
    [HttpDelete("rounds/{waveId:long}/registration")]
    [Tags(ApiTags.Rounds)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Unregister(long waveId, CancellationToken ct)
    {
        await roundsService.UnregisterAsync(waveId, User.GetUserId(), ct);
        return NoContent();
    }

    /// <summary>Cặp câu bị từ chối của chính mình, kèm lý do và link nghe lại để thu lại.</summary>
    /// <remarks>
    /// **Một dòng là một CẶP CÂU**, không phải một bản thu. Từ chối là từ chối cả cặp nên hai
    /// bản luôn đi cùng nhau; `limit` vì vậy đếm theo cặp.
    ///
    /// - `remainingVariants` — bản còn nợ. Cả hai bản bị loại thì ở đây có đủ hai, và màn hình
    ///   thu lại giống hệt lúc thu lần đầu.
    /// - `cs` / `vi` — bản thu cũ kèm link nghe lại (15 phút). Null nghĩa là biến thể đó chưa
    ///   từng thu.
    /// - `canRecord` — thu lại được ngay chưa. False khi câu không còn ở trạng thái đã duyệt
    ///   nội dung; lúc đó phải chờ Reviewer duyệt lại câu, thu luôn sẽ bị từ chối.
    ///
    /// Đọc lý do của cặp và kiểm tra cả hai biến thể trước khi thu lại. Dùng `scriptId` để tìm câu tương ứng
    /// trong gói.
    /// </remarks>
    [HttpGet("recordings/rejected")]
    [ProducesResponseType(typeof(IEnumerable<RejectedPairDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IEnumerable<RejectedPairDto>>> Rejected(
        [FromQuery] int limit = 5, CancellationToken ct = default)
        => Ok(await roundsService.GetRejectedAsync(User.GetUserId(), limit, ct));

    /// <summary>Lịch sử ghi âm của chính mình, kèm kết quả duyệt đã chốt.</summary>
    /// <remarks>
    /// Mỗi dòng là MỘT CẶP bản ghi.
    ///
    /// `?sort=` chỉ nhận `lastRecordedAt` và `scriptId` — trạng thái và thời lượng của
    /// cặp là thứ tính ra sau khi đã cắt trang, nên không sắp xếp được trước đó.
    ///
    /// Dùng mã từng bản thu để mở âm thanh. Khi có nhiều lần thu, đối chiếu thời điểm gần nhất và trạng thái
    /// của cả hai bản trước khi kết luận đã xong.
    /// </remarks>
    [HttpGet("recordings/history")]
    [ProducesResponseType(typeof(PagedResult<SpeakerRecordingHistoryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<SpeakerRecordingHistoryDto>>> RecordingHistory(
        [FromQuery] SpeakerHistoryQuery query, CancellationToken ct)
        => Ok(await roundsService.GetRecordingHistoryAsync(User.GetUserId(), query, ct));

    /// <summary>Lịch sử đóng góp câu của chính mình.</summary>
    /// <remarks>
    /// `?sort=` nhận `createdAt`, `scriptId`, `domain`, `status`.
    ///
    /// Tìm theo mã câu sau khi đóng góp để theo dõi kết quả duyệt. Nếu muốn kiểm tra một yêu cầu sửa câu đã
    /// có, mở lịch sử đề xuất.
    /// </remarks>
    [HttpGet("contributions/history")]
    [ProducesResponseType(typeof(PagedResult<SpeakerContributionHistoryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<SpeakerContributionHistoryDto>>> ContributionHistory(
        [FromQuery] SpeakerContributionHistoryQuery query, CancellationToken ct)
        => Ok(await roundsService.GetContributionHistoryAsync(User.GetUserId(), query, ct));

    /// <summary>Lịch sử đề xuất của chính mình: câu báo lỗi (Report) và câu chỉnh sửa (Edit).</summary>
    /// <remarks>
    /// Mọi trạng thái, **mới nhất trước** — khác hàng chờ của Reviewer (chỉ `Pending`, cũ nhất
    /// trước), nên đề xuất đã bị từ chối vẫn xem lại được.
    ///
    /// Lọc bằng `?kind=Report|Edit` và `?status=Pending|Accepted|Rejected`.
    /// `?sort=` nhận `createdAt`, `proposalId`, `kind`, `scriptId`.
    ///
    /// `original` là câu **đang** có trong kho chứ không phải bản chụp lúc gửi đề xuất: đề xuất
    /// Edit đã duyệt thì `original` chính là bản sửa đã ghi vào câu.
    ///
    /// `decidedAt` có mà `decidedByName` trống nghĩa là câu đã bị loại khỏi kho và đề xuất
    /// tự đóng theo, không phải Reviewer nào xử lý.
    ///
    /// Đối chiếu ID đề xuất với câu gốc và quyết định cuối cùng. Khi đề xuất còn chờ, tránh nộp âm thanh cho
    /// văn bản có thể thay đổi.
    /// </remarks>
    [HttpGet("proposals/history")]
    [ProducesResponseType(typeof(PagedResult<SpeakerProposalHistoryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<SpeakerProposalHistoryDto>>> ProposalHistory(
        [FromQuery] SpeakerProposalHistoryQuery query, CancellationToken ct)
        => Ok(await proposalService.ListForProposerAsync(User.GetUserId(), query, ct));

    /// <summary>Tổng hợp số bản đã nộp / đạt / bị từ chối / đang chờ của chính mình.</summary>
    /// <remarks>
    /// Thống kê cá nhân của Speaker, không cần phân quyền thêm. Dùng cho màn hình cá nhân của người đọc.
    ///
    /// Đọc số liệu theo tài khoản hiện tại. Khi cần xác định nguyên nhân một bản chưa đạt, tra lịch sử cặp và
    /// phần bị từ chối thay vì suy từ tổng số.
    /// </remarks>
    [HttpGet("stats")]
    [ProducesResponseType(typeof(SpeakerStatsDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<SpeakerStatsDto>> Stats(CancellationToken ct)
        => Ok(await roundsService.GetStatsAsync(User.GetUserId(), ct));
}
