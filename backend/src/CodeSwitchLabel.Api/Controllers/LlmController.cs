using CodeSwitchLabel.Api.Infrastructure;
using CodeSwitchLabel.Services.Implementations;
using CodeSwitchLabel.Services.Options;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace CodeSwitchLabel.Api.Controllers;

[ApiController]
[Route("api/llm")]
[Tags(ApiTags.Llm)]
[Authorize(Roles = "Admin")]
public sealed class LlmController(LlmTransport transport, IOptions<LlmOptions> initial,
    IOptionsMonitor<LlmOptions> options) : ControllerBase
{
    /// <summary>Xem hạn mức sử dụng của các mô hình LLM đang cấu hình.</summary>
    /// <remarks>Dành cho Admin. Trả hạn mức request và token, thời điểm có thể thử lại và ngân sách còn lại khi nhà cung cấp có báo cáo các giá trị này. Kết quả bao gồm cả bước gán nhãn ban đầu và bước kiểm tra chéo.</remarks>
    [HttpGet("usage")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public Task<LlmTransport.UsageRow[]> Usage(CancellationToken cancellationToken) =>
        transport.GetUsageAsync(initial.Value.Targets("initial").Concat(
            options.Get(LlmOptions.CrossCheckSectionName).Targets("crossCheck")), cancellationToken);
}
