using CodeSwitchLabel.Api.Infrastructure;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeSwitchLabel.Api.Controllers;

/// <summary>Admin quản lý chủ đề: tạo, đổi tên, xóa mềm.</summary>
[ApiController]
[Route("api/admin/domains")]
[Tags(ApiTags.SystemConfiguration)]
[Authorize(Roles = "Admin")]
public class DomainsController(IDomainService domainService) : ControllerBase
{
    /// <summary>Tạo chủ đề mới. Backend tự sinh `code` và chữ số trong mã câu.</summary>
    /// <remarks>
    /// Trả 409 nếu chủ đề đã tồn tại. Mã chủ đề (`code`) dùng để gắn vào mã câu, không đổi
    /// sau khi tạo.
    ///
    /// Sau khi thêm chủ đề, tra `GET /api/config/topics` và lưu lại code để nhập câu hoặc lọc kho. Dùng cùng
    /// mã trong các lần đổi tên sau.
    /// </remarks>
    [HttpPost]
    [ProducesResponseType(typeof(TopicDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<TopicDto>> Create(
        [FromBody] DomainNameRequest request, CancellationToken ct)
    {
        var created = await domainService.CreateAsync(request.Name, ct);
        return Created($"/api/admin/domains/{created.Code}", created);
    }

    /// <summary>Đổi tên hiển thị. `code` và chữ số trong mã câu không đổi.</summary>
    /// <remarks>
    /// Trả 404 nếu chủ đề không tồn tại, 409 nếu tên mới đã trùng với chủ đề khác.
    ///
    /// Gửi mã hiện có trên URL và tên muốn hiển thị trong nội dung yêu cầu. Làm mới danh mục sau khi đổi để
    /// biểu mẫu chọn chủ đề hiện tên mới.
    /// </remarks>
    [HttpPut("{code}")]
    [ProducesResponseType(typeof(TopicDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<TopicDto>> Rename(
        string code, [FromBody] DomainNameRequest request, CancellationToken ct)
        => Ok(await domainService.RenameAsync(code, request.Name, ct));

    /// <summary>Xóa mềm: chủ đề biến khỏi danh sách chọn, dữ liệu cũ giữ nguyên code.</summary>
    /// <remarks>
    /// Trả 404 nếu chủ đề không tồn tại, 409 nếu chủ đề đang được dùng bởi câu nào đó.
    /// Dữ liệu cũ giữ nguyên code để truy vết.
    ///
    /// Tra kho câu theo mã chủ đề trước khi xóa. Nếu gặp xung đột, kiểm tra những câu đang tham chiếu mã này
    /// trước khi thay đổi danh mục.
    /// </remarks>
    [HttpDelete("{code}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(string code, CancellationToken ct)
    {
        await domainService.DeleteAsync(code, ct);
        return NoContent();
    }
}
