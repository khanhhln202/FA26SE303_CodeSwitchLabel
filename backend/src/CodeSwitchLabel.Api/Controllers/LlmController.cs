using CodeSwitchLabel.Api.Infrastructure;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Implementations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeSwitchLabel.Api.Controllers;

[ApiController]
[Route("api/llm")]
[Tags(ApiTags.Llm)]
[Authorize(Roles = "Admin")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class LlmController(LlmTransport transport, LlmConfigStore configs) : ControllerBase
{
    /// <summary>Xem phiên bản và danh sách cấu hình LLM.</summary>
    /// <remarks>Lấy version và items[].id cho lần cập nhật tiếp theo. hasKey chỉ cho biết đã có khóa hay chưa.</remarks>
    [HttpGet("configs")]
    public object Read() => configs.View();

    /// <summary>Lưu danh sách cấu hình LLM.</summary>
    /// <remarks>Đọc GET /api/llm/configs trước. Giữ đủ các mục cần dùng và gửi version hiện tại. Nếu gặp 409, tải lại rồi áp dụng thay đổi. Xếp model dự phòng theo thứ tự trong cùng bước initial. Bỏ apiKey để giữ khóa.</remarks>
    [HttpPut("configs")]
    [ProducesResponseType(typeof(object), 200)]
    [ProducesResponseType(typeof(ProblemDetails), 409)]
    public async Task<object> Save(LlmSave input, CancellationToken ct)
    {
        await configs.SaveAsync(input, User.GetUserId(), ct);
        return configs.View();
    }

    public sealed record KeyUpdate(long? Version, string ApiKey);

    /// <summary>Thay khóa API của một cấu hình LLM.</summary>
    /// <remarks>Dùng id và version từ GET /api/llm/configs. Nhập khóa mới trong phiên riêng tư. Nếu gặp 409, đọc lại phiên bản.</remarks>
    [HttpPut("configs/{id:guid}/key")]
    [ProducesResponseType(204)]
    [ProducesResponseType(400)]
    [ProducesResponseType(typeof(ProblemDetails), 409)]
    public async Task<IActionResult> SetKey(Guid id, KeyUpdate input, CancellationToken ct)
    {
        if (input.Version is not long version || string.IsNullOrWhiteSpace(input.ApiKey))
            return BadRequest();
        await configs.SetKeyAsync(id, version, input.ApiKey, User.GetUserId(), ct);
        return NoContent();
    }

    /// <summary>Thử kết nối một mô hình.</summary>
    /// <remarks>Sao chép một phần tử items từ GET /api/llm/configs. Kiểm tra endpoint trước khi gửi. Đọc kết quả thử trong phản hồi.</remarks>
    [HttpPost("test")]
    public Task<LlmTransport.ProbeResult> Test(LlmEntry input, CancellationToken ct) =>
        transport.TestAsync(input.Id, configs.Probe(input), ct);

    /// <summary>Thử các mô hình đang bật.</summary>
    /// <remarks>Gửi mảng tối đa 100 cấu hình từ GET /api/llm/configs. Chỉ các mục có isEnabled bằng true được gọi.</remarks>
    [HttpPost("test-all")]
    public Task<LlmTransport.ProbeResult[]> TestAll(LlmEntry[] items, CancellationToken ct)
    {
        if (items.Length > 100 || items.Any(x => x is null))
            throw new UnprocessableException("llm_config", "Tối đa 100 cấu hình.");
        var targets = items.Where(x => x.IsEnabled).Select(x => (x.Id, Target: configs.Probe(x))).ToArray();
        return Task.WhenAll(targets.Select(x => transport.TestAsync(x.Id, x.Target, ct)));
    }

    /// <summary>Liệt kê mô hình của nhà cung cấp.</summary>
    /// <remarks>Dùng cấu hình từ GET /api/llm/configs. Chọn tên trong mảng kết quả cho trường model.</remarks>
    [HttpPost("models")]
    public Task<string[]> Models(LlmEntry input, CancellationToken ct) =>
        transport.ModelsAsync(configs.Probe(input, true), ct);

    /// <summary>Xem mức sử dụng LLM.</summary>
    /// <remarks>Đối chiếu từng dòng với cấu hình của hai bước initial và crossCheck. Kiểm tra isBlocked, blockReason và retryAt. Lỗi 401 cần thay khóa.</remarks>
    [HttpGet("usage")]
    public Task<LlmTransport.UsageRow[]> Usage(CancellationToken ct) =>
        transport.GetUsageAsync(configs.Targets("initial").Concat(configs.Targets("crossCheck")), ct);
}
