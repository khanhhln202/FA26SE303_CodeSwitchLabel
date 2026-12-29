using CodeSwitchLabel.Services.Audio;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeSwitchLabel.Api.Controllers;

[ApiController]
[Authorize(Roles = "Admin")]
public sealed class AsrDiagnosticsController(AsrDiagnostics diagnostics) : ControllerBase
{
    /// <summary>Effective ASR configuration and latest completed calls on this API instance.</summary>
    [HttpGet("api/admin/asr/diagnostics")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public ActionResult<AsrSnapshot> Get() => Ok(diagnostics.Snapshot());
}
