using CodeSwitchLabel.Api.Infrastructure;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace CodeSwitchLabel.Api.Controllers;

[ApiController]
[Route("api/auth")]
[Tags(ApiTags.Authentication)]
public class AuthController(IAuthService authService) : ControllerBase
{
    /// <summary>Đăng nhập và lấy access token.</summary>
    /// <remarks>
    /// Tài khoản demo (chỉ có ở môi trường phát triển), mật khẩu xem trong appsettings.Development.json:
    ///
    /// - admin@codeswitchlabel.local — Admin
    /// - manager@codeswitchlabel.local — Task Manager
    /// - reviewer@codeswitchlabel.local — Reviewer
    /// - speaker1@codeswitchlabel.local — Speaker
    /// - speaker2@codeswitchlabel.local — Speaker
    ///
    /// Kiểm tra `user.role` và `user.hasSpeakerProfile` để chọn màn hình sau đăng nhập. Dùng `expiresAt` để xác
    /// định thời điểm cần xác thực lại. Sai email hoặc mật khẩu trả 400 `invalid_credentials`. Tài khoản bị
    /// vô hiệu hóa trả 403 `account_disabled`.
    /// </remarks>
    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [ProducesResponseType(typeof(LoginResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<LoginResponse>> Login(
        [FromBody] LoginRequest request, CancellationToken ct)
        => Ok(await authService.LoginAsync(request, ct));

    /// <summary>Xác minh Google ID token và đổi token đăng nhập ứng dụng.</summary>
    /// <remarks>
    /// Cho phép đăng nhập bằng tài khoản Google mà không cần mật khẩu ứng dụng. Nếu dịch vụ
    /// Google chưa cấu hình thì trả 503. Chép accessToken rồi bấm **Authorize** để gọi các endpoint khác.
    ///
    /// Gửi credential do Google Sign-In trả về cho ứng dụng. Khi thông tin Google hết hiệu lực, lấy
    /// credential mới từ luồng Google trước khi thử lại. Tài khoản Google phải có email đã xác minh. Lỗi
    /// `google_auth_not_configured` cần xử lý ở cấu hình máy chủ.
    /// </remarks>
    [HttpPost("google")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [ProducesResponseType(typeof(LoginResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<LoginResponse>> GoogleLogin(
        [FromBody] GoogleLoginRequest request, CancellationToken ct)
        => Ok(await authService.GoogleLoginAsync(request, ct));

    /// <summary>Tình nguyện viên tự đăng ký làm Speaker — hoạt động ngay, không qua duyệt.</summary>
    /// <remarks>
    /// Tạo tài khoản Speaker ở trạng thái Active kèm hồ sơ người đọc (nếu gửi).
    /// Email lưu chữ thường; trùng email trả 409. Mật khẩu 8-128 ký tự.
    ///
    /// Dùng khi tự đăng ký tài khoản người đọc. Nếu email đã tồn tại, kiểm tra tài khoản cũ trước khi gửi
    /// lại, kể cả khi chỉ thay đổi chữ hoa và chữ thường.
    /// </remarks>
    [HttpPost("register-speaker")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [ProducesResponseType(typeof(LoginResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<LoginResponse>> RegisterSpeaker(
        [FromBody] RegisterSpeakerRequest request, CancellationToken ct)
        => Ok(await authService.RegisterSpeakerAsync(request, ct));

    /// <summary>Lưu bản giấy cam kết đã ký hoàn chỉnh dạng PDF.</summary>
    /// <remarks>
    /// Gọi sau khi đăng nhập. Gửi multipart: `version` và `document` bắt buộc.
    /// `document` phải là PDF hoàn chỉnh tối đa 10 MB. `signatureDataUrl` chỉ để tương thích
    /// client cũ; backend không ghép lại chữ ký và không tạo PDF.
    /// Bản mới ghi đè bản PDF và thông tin đồng ý mới nhất của cùng người.
    ///
    /// Đối chiếu phiên bản trên tệp đã ký với văn bản đã đọc. Sau khi gửi, kiểm tra `GET /api/me/consent` và
    /// tải lại tệp nếu cần xác minh bằng chứng.
    /// </remarks>
    [HttpPost("consent")]
    [Authorize]
    [RequestSizeLimit(10 * 1024 * 1024)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> AcceptConsent(
        [FromForm] AcceptConsentRequest request, IFormFile? document, CancellationToken ct)
    {
        if (document is null || document.Length == 0)
        {
            return BadRequest(new ProblemDetails { Title = "Phải nộp bản PDF cam kết đã ký." });
        }

        if (document.Length > 10 * 1024 * 1024)
        {
            return BadRequest(new ProblemDetails { Title = "Bản PDF cam kết không được vượt quá 10 MB." });
        }

        if (!string.Equals(document.ContentType, "application/pdf", StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new ProblemDetails { Title = "Tệp cam kết phải có định dạng PDF." });
        }

        await using var checkStream = document.OpenReadStream();
        var header = new byte[5];
        var read = await checkStream.ReadAsync(header.AsMemory(0, header.Length), ct);
        if (read < header.Length
            || header[0] != (byte)'%'
            || header[1] != (byte)'P'
            || header[2] != (byte)'D'
            || header[3] != (byte)'F'
            || header[4] != (byte)'-')
        {
            return BadRequest(new ProblemDetails { Title = "Nội dung tệp không phải PDF hợp lệ." });
        }

        await authService.AcceptConsentAsync(
            User.GetUserId(), request.Version, request.SignatureDataUrl,
            document is { Length: > 0 } ? document.OpenReadStream() : null,
            document?.FileName, document?.ContentType, ct);

        return NoContent();
    }

    /// <summary>Thông tin tài khoản đang đăng nhập.</summary>
    /// <remarks>
    /// Đọc từ database chứ không từ token, nên vai và trạng thái luôn là mới nhất.
    ///
    /// Dùng để đồng bộ thông tin tài khoản sau khi sửa hồ sơ hoặc được đổi vai trò. Kết quả đọc không cấp lại
    /// JWT đã phát hành.
    /// </remarks>
    [HttpGet("me")]
    [Authorize]
    [ProducesResponseType(typeof(CurrentUserDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<CurrentUserDto>> Me(CancellationToken ct)
        => Ok(await authService.GetCurrentUserAsync(User.GetUserId(), ct));
}
