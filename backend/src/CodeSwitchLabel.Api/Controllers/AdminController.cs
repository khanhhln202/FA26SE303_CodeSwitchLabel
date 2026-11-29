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
    /// </remarks>
    [HttpGet("api/rejection-reasons")]
    [ProducesResponseType(typeof(IEnumerable<ReasonDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IEnumerable<ReasonDto>>> RejectionReasons(
        [FromQuery] bool activeOnly = true, CancellationToken ct = default)
        => Ok(await reasonService.GetRejectionReasonsAsync(activeOnly, ct));

    /// <summary>Lý do từ chối NỘI DUNG CÂU, dùng khi duyệt văn bản trước lúc thu.</summary>
    /// <remarks>
    /// Chỉ Reviewer và Task Manager cần dùng: lý do này gắn vào câu khi duyệt văn bản
    /// trước khi câu được phép thu âm. Mật khẩu không liên quan đến chất lượng âm thanh.
    /// </remarks>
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
    /// Chỉ Admin được gọi. Tham số được áp dụng ngay lập tức, không cần khởi động lại API.
    /// Trả 404 nếu khoá không tồn tại.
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
    /// Chỉ Admin được xem.
    /// </remarks>
    [HttpGet("dashboard")]
    [ProducesResponseType(typeof(DashboardDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<DashboardDto>> Dashboard(CancellationToken ct)
        => Ok(await statistics.GetDashboardAsync(ct));

    /// <summary>Chất lượng theo từng người đọc: số bản nộp, số đạt, số bị từ chối, tỉ lệ đạt.</summary>
    /// <remarks>
    /// Chỉ Admin được xem. Tỉ lệ đạt = số bản duyệt đạt / tổng số bản nộp của người đọc đó.
    /// </remarks>
    [HttpGet("statistics/speakers")]
    [ProducesResponseType(typeof(IEnumerable<SpeakerQualityDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IEnumerable<SpeakerQualityDto>>> Speakers(CancellationToken ct)
        => Ok(await statistics.GetSpeakerQualityAsync(ct));

    /// <summary>Số lượt duyệt audio và số báo lỗi nội dung đã xử lý của từng Reviewer.</summary>
    /// <remarks>
    /// Chỉ Admin được xem. Dùng để đánh giá năng suất và độ nghiêm của từng Reviewer.
    /// </remarks>
    [HttpGet("statistics/reviewers")]
    [ProducesResponseType(typeof(IEnumerable<ReviewerQualityDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IEnumerable<ReviewerQualityDto>>> Reviewers(CancellationToken ct)
        => Ok(await statistics.GetReviewerQualityAsync(ct));

    /// <summary>Nguyên nhân từ chối phổ biến — xếp theo số lần bị dùng.</summary>
    /// <remarks>
    /// Chỉ Admin được xem. Giúp nhóm quản trị biết lỗi thường gặp nhất để điều chỉnh hướng dẫn người đọc.
    /// </remarks>
    [HttpGet("statistics/rejection-reasons")]
    [ProducesResponseType(typeof(IEnumerable<RejectionStatDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IEnumerable<RejectionStatDto>>> RejectionStats(CancellationToken ct)
        => Ok(await statistics.GetRejectionStatsAsync(ct));

    /// <summary>Tiến độ từng đợt: chỉ tiêu, phần đã chia cho task, phần còn lại, số task đã xong.</summary>
    /// <remarks>
    /// Chỉ Admin được xem. Phần còn lại = chỉ tiêu đợt − tổng chỉ tiêu task đã chia trong đợt.
    /// </remarks>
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
