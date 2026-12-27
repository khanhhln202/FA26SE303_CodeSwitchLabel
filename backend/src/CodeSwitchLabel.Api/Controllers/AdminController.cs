using System.ComponentModel.DataAnnotations;
using CodeSwitchLabel.Api.Infrastructure;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeSwitchLabel.Api.Controllers;

/// <summary>Danh mục lý do — Reviewer và Speaker đọc để chọn khi từ chối.</summary>
[ApiController]
[Tags(ApiTags.RejectionReasons)]
[Authorize]
public class ReasonsController(IReasonService reasonService) : ControllerBase
{
    /// <summary>Lý do từ chối BẢN GHI ÂM, chia theo bốn nhóm: nội dung, âm thanh, phát âm, khác.</summary>
    /// <remarks>
    /// Lý do thuộc nhóm **content** là lỗi của bản ghi — người đọc đọc lệch văn bản.
    /// Từ V18, từ chối bản ghi vì nhóm này **không** đưa cặp câu về chờ duyệt nội dung nữa;
    /// câu giữ nguyên `Validated` và chỉ cần thu lại. Câu viết sai thật thì dùng đề xuất sửa câu.
    ///
    /// Khi từ chối âm thanh, lưu mã lý do vào `rejectionReasonCodes`. Nếu bản thu sai dù câu nguồn đúng, chọn
    /// lỗi bản thu để xử lý đúng đối tượng.
    /// </remarks>
    [SharedRead]
    [HttpGet("api/rejection-reasons")]
    [ProducesResponseType(typeof(IEnumerable<ReasonDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IEnumerable<ReasonDto>>> RejectionReasons(
        [FromQuery] bool activeOnly = true, CancellationToken ct = default)
        => Ok(await reasonService.GetRejectionReasonsAsync(activeOnly, ct));

    /// <summary>Lý do từ chối NỘI DUNG CÂU, dùng khi duyệt văn bản trước lúc thu.</summary>
    /// <remarks>
    /// Chỉ Reviewer và Task Manager cần dùng: lý do này gắn vào câu khi duyệt văn bản
    /// trước khi câu được phép thu âm. Mật khẩu không liên quan đến chất lượng âm thanh.
    ///
    /// Khi chính văn bản nguồn có lỗi, lấy mã ở đây cho `errorReasonCode`. Không dùng mã này thay cho lý do
    /// từ chối chất lượng âm thanh.
    /// </remarks>
    [SharedRead]
    [HttpGet("api/script-error-reasons")]
    [ProducesResponseType(typeof(IEnumerable<ReasonDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IEnumerable<ReasonDto>>> ScriptErrorReasons(
        [FromQuery] bool activeOnly = true, CancellationToken ct = default)
        => Ok(await reasonService.GetScriptErrorReasonsAsync(activeOnly, ct));
}

/// <summary>Tham số hệ thống — đổi được lúc chạy, không phải deploy lại.</summary>
[ApiController]
[Route("api/admin/config")]
[Tags(ApiTags.SystemConfiguration)]
[Authorize(Roles = "Admin")]
public class SystemConfigController(ISystemConfigService configService) : ControllerBase
{
    /// <summary>Đổi giá trị một tham số.</summary>
    /// <remarks>
    /// Tham số được áp dụng ngay lập tức, không cần khởi động lại API.
    /// Trả 404 nếu khoá không tồn tại.
    ///
    /// Đọc giá trị và kiểu hiện tại bằng `GET /api/config/{key}` trước khi ghi. Sau khi cập nhật, đọc lại
    /// chính khóa đó để kiểm tra giá trị ứng dụng sẽ nhận.
    /// </remarks>
    [HttpPut("{key}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Update(
        string key, [FromBody] UpdateConfigRequest request, CancellationToken ct)
    {
        await configService.UpdateAsync(key, request.Value, User.GetUserId(), ct);
        return NoContent();
    }
}

/// <summary>
/// Số liệu tổng hợp cho Admin. Mọi con số đọc thẳng từ view có sẵn trong lược đồ,
/// nên số trên màn hình và số trong báo cáo SQL luôn khớp nhau.
/// </summary>
[ApiController]
[Route("api/admin")]
[Tags(ApiTags.Statistics)]
[Authorize(Roles = "Admin")]
public class StatisticsController(IStatisticsService statistics) : ControllerBase
{
    /// <summary>Bảng tổng quan: số câu, số bản ghi, tổng thời lượng đã duyệt đạt, số người tham gia.</summary>
    /// <remarks>
    /// Số liệu đọc thẳng từ view có sẵn trong lược đồ, nên luôn khớp với báo cáo SQL.
    ///
    /// Dùng số tổng hợp làm mốc đối chiếu với báo cáo chi tiết. Khi số liệu khác nhau, kiểm tra phạm vi và
    /// thời điểm truy vấn của từng báo cáo.
    /// </remarks>
    [SharedRead]
    [HttpGet("dashboard")]
    [ProducesResponseType(typeof(DashboardDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<DashboardDto>> Dashboard(CancellationToken ct)
        => Ok(await statistics.GetDashboardAsync(ct));

    /// <summary>Chất lượng theo từng người đọc: số bản nộp, số đạt, số bị từ chối, tỉ lệ đạt.</summary>
    /// <remarks>
    /// Tỉ lệ đạt = số bản duyệt đạt / tổng số bản nộp của người đọc đó.
    ///
    /// Đối chiếu số bản đã nộp với số bản đạt của cùng Speaker. Một cặp CS và VI có hai bản thu nên số bản
    /// ghi không tương đương số cặp hoàn chỉnh.
    /// </remarks>
    [SharedRead]
    [HttpGet("statistics/speakers")]
    [ProducesResponseType(typeof(IEnumerable<SpeakerQualityDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IEnumerable<SpeakerQualityDto>>> Speakers(CancellationToken ct)
        => Ok(await statistics.GetSpeakerQualityAsync(ct));

    /// <summary>Số lượt duyệt audio và số báo lỗi nội dung đã xử lý của từng Reviewer.</summary>
    /// <remarks>
    /// Dùng để đánh giá năng suất và độ nghiêm của từng Reviewer.
    ///
    /// Đọc số lượt đánh giá cùng tỷ lệ chấp nhận. Một bản ghi có thể được nhiều người duyệt, vì vậy cộng lượt
    /// của các Reviewer sẽ không cho số bản ghi duy nhất.
    /// </remarks>
    [SharedRead]
    [HttpGet("statistics/reviewers")]
    [ProducesResponseType(typeof(IEnumerable<ReviewerQualityDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IEnumerable<ReviewerQualityDto>>> Reviewers(CancellationToken ct)
        => Ok(await statistics.GetReviewerQualityAsync(ct));

    /// <summary>Nguyên nhân từ chối phổ biến — xếp theo số lần bị dùng.</summary>
    /// <remarks>
    /// Giúp nhóm quản trị biết lỗi thường gặp nhất để điều chỉnh hướng dẫn người đọc.
    ///
    /// Đối chiếu mã với `GET /api/rejection-reasons`. Một quyết định có thể kèm nhiều mã, nên tránh suy ra số
    /// bản bị loại bằng cách cộng mọi nhóm lý do.
    /// </remarks>
    [SharedRead]
    [HttpGet("statistics/rejection-reasons")]
    [ProducesResponseType(typeof(IEnumerable<RejectionStatDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IEnumerable<RejectionStatDto>>> RejectionStats(CancellationToken ct)
        => Ok(await statistics.GetRejectionStatsAsync(ct));

    /// <summary>Tiến độ từng đợt cùng các trường legacy và số task đã xong.</summary>
    /// <remarks>
    /// Các trường chỉ tiêu Wave được giữ cho tương thích; chúng không giới hạn task.
    ///
    /// Dùng `waveId` để mở dashboard của đợt cần điều tra. Khi kiểm tra phần việc còn thiếu, đối chiếu thêm
    /// chỉ tiêu và phân công ở từng task.
    /// </remarks>
    [SharedRead]
    [HttpGet("statistics/waves")]
    [ProducesResponseType(typeof(IEnumerable<WaveProgressDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IEnumerable<WaveProgressDto>>> Waves(CancellationToken ct)
        => Ok(await statistics.GetWaveProgressAsync(ct));
}

public record UpdateConfigRequest
{
    [Required(ErrorMessage = "Giá trị không được để trống.")]
    [StringLength(1000)]
    public string Value { get; init; } = string.Empty;
}
