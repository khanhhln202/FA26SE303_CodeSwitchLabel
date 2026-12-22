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
[Tags(ApiTags.ManagerWarehouse)]
[Authorize(Roles = "TaskManager,Admin")]
public class ManagerWarehouseController(CodeSwitchLabelDbContext db) : ControllerBase
{
    /// <summary>Liệt kê video nguồn trong kho của Task Manager.</summary>
    /// <remarks>
    /// Task Manager thấy video do Admin hoặc chính mình nộp. Admin thấy video do Admin nộp. Danh sách có phân trang và cờ sẵn sàng giao. Dùng `assignableOnly=true` để chỉ lấy video có thể đưa vào task Video.
    ///
    /// Chọn `sourceVideoId` từ danh sách thuộc phạm vi quản lý. Mở chi tiết để kiểm tra phân đoạn trước khi
    /// đưa video vào nhiệm vụ.
    /// </remarks>
    [HttpGet("source-videos")]
    public async Task<PagedResult<WarehouseVideoDto>> Videos(
        [FromQuery] PageRequest page, [FromQuery] bool assignableOnly, CancellationToken ct)
    {
        var query = from video in VisibleVideos()
                    select new { Video = video, IsAssignable = AssignableVideos().Any(v => v.SourceVideoId == video.SourceVideoId) };
        if (assignableOnly) query = query.Where(v => v.IsAssignable);

        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(v => v.Video.CreatedAt).ThenByDescending(v => v.Video.SourceVideoId)
            .Skip((page.Page - 1) * page.PageSize).Take(page.PageSize)
            .Select(v => new WarehouseVideoDto(v.Video.SourceVideoId, v.Video.YoutubeUrl, v.Video.Title,
                v.Video.Status, v.Video.Segments.Count, v.Video.CreatedAt, v.IsAssignable, v.Video.DurationSec))
            .ToListAsync(ct);
        return new(items, page.Page, page.PageSize, total);
    }

    /// <summary>Xem chi tiết video nguồn và các đoạn transcript.</summary>
    /// <remarks>
    /// Trả văn bản, mốc thời gian, nhãn ngôn ngữ, nghĩa từ và tiến độ duyệt của từng đoạn theo thứ tự. Trả 404 nếu video không có trong kho người gọi được xem.
    ///
    /// Đối chiếu thứ tự đoạn với thời gian bắt đầu và kết thúc trên nguồn. Xem riêng tiến độ transcript và
    /// nhãn khi xác định phần việc còn lại.
    /// </remarks>
    [HttpGet("source-videos/{id:long}")]
    public async Task<ActionResult<WarehouseVideoDetailDto>> Video(long id, CancellationToken ct)
    {
        var video = await VisibleVideos().Where(v => v.SourceVideoId == id)
            .Select(v => new WarehouseVideoDto(v.SourceVideoId, v.YoutubeUrl, v.Title, v.Status,
                v.Segments.Count, v.CreatedAt, AssignableVideos().Any(p => p.SourceVideoId == id), v.DurationSec))
            .SingleOrDefaultAsync(ct);
        if (video is null) return NotFound();

        var segments = await VisibleVideos().Where(v => v.SourceVideoId == id)
            .SelectMany(v => v.Segments)
            .OrderBy(s => s.Position)
            .Select(s => new WarehouseVideoSegmentDto(s.Position, s.StartSec, s.EndSec, s.Text,
                s.SourceSegmentId, s.Language, s.TaggedText, AlignmentItem.Deserialize(s.Alignment),
                s.TranscriptReviewedBy != null, s.LabelsReviewedBy != null, s.LabelNeedsReview))
            .ToListAsync(ct);
        return Ok(new WarehouseVideoDetailDto(video with { SegmentCount = segments.Count }, segments));
    }

    /// <summary>Liệt kê câu sẵn sàng giao ghi âm trong kho của một đợt.</summary>
    /// <remarks>
    /// Trả các cặp câu cs/vi có phân trang để chọn khi tạo task ghi âm. Admin và Task Manager xem được mọi đợt. Trả 404 nếu đợt không tồn tại.
    ///
    /// Giữ `waveId` khi phân trang để tránh trộn câu từ nhiều đợt. Kiểm tra lại tính khả dụng trước khi chốt
    /// danh sách `scriptId`.
    /// </remarks>
    [HttpGet("waves/{id:long}/scripts")]
    public async Task<ActionResult<PagedResult<WarehouseScriptDto>>> WaveScripts(
        long id, [FromQuery] PageRequest page, CancellationToken ct)
    {
        if (!await db.Waves.AnyAsync(w => w.WaveId == id, ct))
            return NotFound();

        var query = TaskRepository.AvailableWarehouseScripts(db).Where(s => s.WaveId == id);
        var total = await query.CountAsync(ct);
        var items = await query.OrderBy(s => s.ScriptId)
            .Skip((page.Page - 1) * page.PageSize).Take(page.PageSize)
            .Select(s => new WarehouseScriptDto(s.ScriptId, s.CsContent, s.ViContent)).ToListAsync(ct);
        return Ok(new PagedResult<WarehouseScriptDto>(items, page.Page, page.PageSize, total));
    }

    private long? ManagerId => User?.IsInRole("TaskManager") == true ? User.GetUserId() : null;

    private IQueryable<SourceVideo> VisibleVideos()
    {
        var managerId = ManagerId;
        return db.SourceVideos.AsNoTracking().Where(v => v.Submitter.Role.RoleName == RoleName.Admin ||
            (managerId.HasValue && v.SubmittedBy == managerId.Value));
    }

    private IQueryable<SourceVideo> AssignableVideos() => TaskRepository.AssignableWarehouseVideos(db, ManagerId);
}

public record WarehouseVideoDto(long SourceVideoId, string YoutubeUrl, string? Title, SourceVideoStatus Status,
    int SegmentCount, DateTimeOffset CreatedAt, bool IsAssignable, decimal? DurationSec);

public record WarehouseVideoDetailDto(WarehouseVideoDto Video, IReadOnlyList<WarehouseVideoSegmentDto> Segments);

public record WarehouseVideoSegmentDto(int Position, decimal StartSec, decimal EndSec, string Text,
    long SourceSegmentId, string? Language, string? TaggedText, IReadOnlyList<AlignmentItem>? Alignment,
    bool TranscriptCompleted, bool LabelsCompleted, bool LabelNeedsReview);

public record WarehouseScriptDto(string ScriptId, string CsContent, string ViContent);
