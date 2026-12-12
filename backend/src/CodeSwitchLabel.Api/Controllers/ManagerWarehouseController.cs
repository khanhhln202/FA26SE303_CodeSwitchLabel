using CodeSwitchLabel.Api.Infrastructure;
using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Repositories.Repositories;
using CodeSwitchLabel.Services.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchLabel.Api.Controllers;

[ApiController]
[Route("api/task-manager")]
[Authorize(Roles = "TaskManager,Admin")]
public class ManagerWarehouseController(CodeSwitchLabelDbContext db) : ControllerBase
{
    [HttpGet("source-videos")]
    public async Task<PagedResult<WarehouseVideoDto>> Videos(
        [FromQuery] PageRequest page, [FromQuery] bool assignableOnly, CancellationToken ct)
    {
        var query = from video in AdminVideos()
                    select new { Video = video, IsAssignable = AssignableVideos().Any(v => v.SourceVideoId == video.SourceVideoId) };
        if (assignableOnly) query = query.Where(v => v.IsAssignable);

        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(v => v.Video.CreatedAt).ThenByDescending(v => v.Video.SourceVideoId)
            .Skip((page.Page - 1) * page.PageSize).Take(page.PageSize)
            .Select(v => new WarehouseVideoDto(v.Video.SourceVideoId, v.Video.YoutubeUrl, v.Video.Title,
                v.Video.Status, v.Video.Segments.Count, v.Video.CreatedAt, v.IsAssignable))
            .ToListAsync(ct);
        return new(items, page.Page, page.PageSize, total);
    }

    [HttpGet("source-videos/{id:long}")]
    public async Task<ActionResult<WarehouseVideoDetailDto>> Video(long id, CancellationToken ct)
    {
        var video = await AdminVideos().Where(v => v.SourceVideoId == id)
            .Select(v => new WarehouseVideoDto(v.SourceVideoId, v.YoutubeUrl, v.Title, v.Status,
                v.Segments.Count, v.CreatedAt, AssignableVideos().Any(p => p.SourceVideoId == id)))
            .SingleOrDefaultAsync(ct);
        if (video is null) return NotFound();

        var segments = await AdminVideos().Where(v => v.SourceVideoId == id)
            .SelectMany(v => v.Segments)
            .OrderBy(s => s.Position)
            .Select(s => new WarehouseVideoSegmentDto(s.Position, s.StartSec, s.EndSec, s.Text))
            .ToListAsync(ct);
        return Ok(new WarehouseVideoDetailDto(video with { SegmentCount = segments.Count }, segments));
    }

    [HttpGet("waves/{id:long}/scripts")]
    public async Task<ActionResult<PagedResult<WarehouseScriptDto>>> WaveScripts(
        long id, [FromQuery] PageRequest page, CancellationToken ct)
    {
        var userId = User.GetUserId();
        var isAdmin = User.IsInRole("Admin");
        if (!await db.Waves.AnyAsync(w => w.WaveId == id && (isAdmin || w.AssignedTo == userId), ct))
            return NotFound();

        var query = TaskRepository.AvailableWarehouseScripts(db).Where(s => s.WaveId == id);
        var total = await query.CountAsync(ct);
        var items = await query.OrderBy(s => s.ScriptId)
            .Skip((page.Page - 1) * page.PageSize).Take(page.PageSize)
            .Select(s => new WarehouseScriptDto(s.ScriptId, s.CsContent, s.ViContent)).ToListAsync(ct);
        return Ok(new PagedResult<WarehouseScriptDto>(items, page.Page, page.PageSize, total));
    }

    private IQueryable<SourceVideo> AdminVideos() =>
        db.SourceVideos.AsNoTracking().Where(v => v.Submitter.Role.RoleName == RoleName.Admin);

    private IQueryable<SourceVideo> AssignableVideos() =>
        db.SourceVideos.Where(v => v.Status == SourceVideoStatus.ReadyForTranscriptReview &&
            v.Segments.Any() && v.ClaimedBy == null && v.TranscriptAssignedTo == null && v.LabelsAssignedTo == null &&
            !db.TaskVideos.Any(tv => tv.SourceVideoId == v.SourceVideoId &&
                (tv.Status == TaskVideoStatus.Queued || tv.Status == TaskVideoStatus.InReview)));
}

public record WarehouseVideoDto(long SourceVideoId, string YoutubeUrl, string? Title, SourceVideoStatus Status,
    int SegmentCount, DateTimeOffset CreatedAt, bool IsAssignable);

public record WarehouseVideoDetailDto(WarehouseVideoDto Video, IReadOnlyList<WarehouseVideoSegmentDto> Segments);

public record WarehouseVideoSegmentDto(int Position, decimal StartSec, decimal EndSec, string Text);

public record WarehouseScriptDto(string ScriptId, string CsContent, string ViContent);
