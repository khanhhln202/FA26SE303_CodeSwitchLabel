using CodeSwitchLabel.Services.Implementations;
using CodeSwitchLabel.Services.Options;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace CodeSwitchLabel.Api.Controllers;

[ApiController]
[Route("api/llm")]
[Authorize(Roles = "Admin")]
public sealed class LlmController(LlmTransport transport, IOptions<LlmOptions> initial,
    IOptionsMonitor<LlmOptions> options) : ControllerBase
{
    [HttpGet("usage")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public Task<LlmTransport.UsageRow[]> Usage(CancellationToken cancellationToken) =>
        transport.GetUsageAsync(initial.Value.Targets("initial").Concat(
            options.Get(LlmOptions.CrossCheckSectionName).Targets("crossCheck")), cancellationToken);
}
