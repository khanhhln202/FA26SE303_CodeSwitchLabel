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
    [HttpGet("configs")]
    public object Read() => configs.View();

    [HttpPut("configs")]
    public async Task<object> Save(LlmSave input, CancellationToken ct)
    {
        await configs.SaveAsync(input, User.GetUserId(), ct);
        return configs.View();
    }

    [HttpPost("test")]
    public Task<LlmTransport.ProbeResult> Test(LlmEntry input, CancellationToken ct) =>
        transport.TestAsync(input.Id, configs.Probe(input), ct);

    [HttpPost("test-all")]
    public Task<LlmTransport.ProbeResult[]> TestAll(LlmEntry[] items, CancellationToken ct)
    {
        if (items.Length > 100 || items.Any(x => x is null))
            throw new UnprocessableException("llm_config", "Tối đa 100 cấu hình.");
        var targets = items.Where(x => x.IsEnabled).Select(x => (x.Id, Target: configs.Probe(x))).ToArray();
        return Task.WhenAll(targets.Select(x => transport.TestAsync(x.Id, x.Target, ct)));
    }

    [HttpPost("models")]
    public Task<string[]> Models(LlmEntry input, CancellationToken ct) =>
        transport.ModelsAsync(configs.Probe(input, true), ct);

    [HttpGet("usage")]
    public Task<LlmTransport.UsageRow[]> Usage(CancellationToken ct) =>
        transport.GetUsageAsync(configs.Targets("initial").Concat(configs.Targets("crossCheck")), ct);
}
