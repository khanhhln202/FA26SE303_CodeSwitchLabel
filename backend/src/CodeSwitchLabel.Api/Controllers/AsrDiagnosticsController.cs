using CodeSwitchLabel.Services.Audio;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeSwitchLabel.Api.Controllers;

[ApiController]
[Tags(CodeSwitchLabel.Api.Infrastructure.ApiTags.AiReview)]
[Authorize(Roles = "Admin")]
public sealed class AsrDiagnosticsController(AsrDiagnostics diagnostics) : ControllerBase
{
    /// <summary>Effective ASR configuration and latest completed calls on this API instance.</summary>
    /// <remarks>Kiểm tra nhà cung cấp chính và dự phòng sau một lượt duyệt AI. Xem fallbackReason để biết vì sao hệ thống chuyển sang đường dự phòng. Lịch sử chỉ lưu trên tiến trình API hiện tại.</remarks>
    [HttpGet("api/admin/asr/diagnostics")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public ActionResult<AsrSnapshot> Get() => Ok(diagnostics.Snapshot());
}
