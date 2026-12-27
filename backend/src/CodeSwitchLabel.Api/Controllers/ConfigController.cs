using CodeSwitchLabel.Api.Infrastructure;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace CodeSwitchLabel.Api.Controllers;

/// <summary>Tham số hệ thống cho mọi vai — đầu đọc duy nhất của cấu hình.</summary>
/// <remarks>
/// Speaker/Reviewer cần `maxEnglishWords` và danh sách chủ đề để validate form
/// mà không phải là Admin. Ghi vẫn chỉ Admin qua `PUT /api/admin/config/{key}`.
/// </remarks>
[ApiController]
[Route("api/config")]
[Tags(ApiTags.SystemConfiguration)]
[Authorize]
public class ConfigController(
    ISystemConfigService configService,
    IDomainService domainService) : ControllerBase
{
    /// <summary>Toàn bộ tham số hệ thống (đọc).</summary>
    /// <remarks>
    /// Mọi vai được đọc, nhưng ghi vẫn chỉ Admin qua `PUT /api/admin/config/{key}`.
    /// Dùng để FE nạp cấu hình khi khởi động.
    ///
    /// Dùng khi cần nhiều tham số trong cùng lần tải. Đọc theo khóa và kiểu giá trị thay vì dựa vào thứ tự
    /// các phần tử trả về.
    /// </remarks>
    [SharedRead]
    [HttpGet]
    [ProducesResponseType(typeof(IEnumerable<SystemConfigDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IEnumerable<SystemConfigDto>>> GetAll(CancellationToken ct)
        => Ok(await configService.GetAllAsync(ct));

    /// <summary>Một tham số theo khoá.</summary>
    /// <remarks>
    /// Trả 404 nếu khoá không tồn tại. Ghi vẫn chỉ Admin qua `PUT /api/admin/config/{key}`.
    ///
    /// Chọn cách đọc này khi chỉ cần làm mới một tham số. Nếu gặp 404, đối chiếu danh sách khóa thực tế trước
    /// khi gửi yêu cầu cập nhật.
    /// </remarks>
    [SharedRead]
    [HttpGet("{key}")]
    [ProducesResponseType(typeof(SystemConfigDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<SystemConfigDto>> Get(string key, CancellationToken ct)
        => Ok(await configService.GetAsync(key, ct));

    /// <summary>Danh sách chủ đề (domain) đang dùng.</summary>
    /// <remarks>
    /// FE dùng cho ô chọn chủ đề, thay cho `admin_topic_config_v2` local.
    /// `includeInactive=true` (màn Admin) trả cả chủ đề đã xóa mềm để hiển thị dữ liệu cũ.
    ///
    /// Dùng mã trong kết quả làm giá trị domain khi nhập câu. Giữ tên hiển thị cho giao diện để việc đổi tên
    /// chủ đề không làm sai mã đã chọn.
    /// </remarks>
    [HttpGet("topics")]
    [ProducesResponseType(typeof(IEnumerable<TopicDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<IEnumerable<TopicDto>>> Topics(
        [FromQuery] bool includeInactive, CancellationToken ct)
    {
        // Danh sách chủ đề đã xóa mềm chỉ dành cho màn Admin.
        if (includeInactive && !User.IsInRole("Admin"))
        {
            return Forbid();
        }

        return Ok(await domainService.ListAsync(includeInactive, ct));
    }
}
