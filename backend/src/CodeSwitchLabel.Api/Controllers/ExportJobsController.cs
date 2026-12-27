using System.Text.Json;
using CodeSwitchLabel.Api.Infrastructure;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Repositories.Storage;
using CodeSwitchLabel.Services.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchLabel.Api.Controllers;

[Tags(ApiTags.Datasets)]
[ApiController, Route("api/admin/jobs"), Authorize(Roles = "Admin")]
public sealed class ExportJobsController(CodeSwitchLabelDbContext db, IObjectStorage storage) : ControllerBase
{
    public sealed record ExportJobRequest(string Kind, List<string>? RecordingIds);
    public sealed record Job(long Id, string Status, int Processed, int Total, string? Error, DateTimeOffset Created);

    /// <summary>Xếp hàng xuất dữ liệu hoặc báo cáo.</summary>
    /// <remarks>Chọn dataset kèm mã bản ghi, corpus cho toàn bộ video đã duyệt hoặc report để đếm bản ghi. Dùng mã trả về để theo dõi.</remarks>
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [HttpPost, EnableRateLimiting("job-submit")]
    public async Task<IActionResult> Submit(ExportJobRequest input, CancellationToken ct)
    {
        if (input.Kind is not ("dataset" or "corpus" or "report")) return BadRequest();
        var ids = input.RecordingIds ?? [];
        if (input.Kind == "dataset" && (ids.Count is 0 or > 1000 ||
            ids.Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 255))) return BadRequest();
        if (input.Kind != "dataset" && ids.Count != 0) return BadRequest();

        var payload = JsonSerializer.Serialize(new ExportSpeakerDataRequest { RecordingIds = ids.Distinct().Order().ToList() });
        var owner = User.GetUserId();
        // Serialize duplicate clicks for this user, including requests from separate API replicas.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(431510, hashint8({owner}))", ct);
        var id = await db.Database.SqlQuery<long>($"""
            SELECT job_id AS "Value" FROM background_job
            WHERE submitted_by = {owner} AND kind = {input.Kind} AND request = {payload}::jsonb
              AND status IN ('Queued','Processing') ORDER BY job_id DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);
        if (id == 0)
        {
            var rows = await db.Database.SqlQuery<long>($"""
                INSERT INTO background_job (submitted_by, kind, request, file_name, file_key, total)
                VALUES ({owner}, {input.Kind}, {payload}::jsonb, '', '', 2)
                RETURNING job_id AS "Value"
                """).ToListAsync(ct);
            id = rows.Single();
        }
        await tx.CommitAsync(ct);
        return Accepted(new { id });
    }

    /// <summary>Xem tiến độ xuất dữ liệu.</summary>
    /// <remarks>Chọn loại dataset, corpus hoặc report để xem 20 tác vụ gần nhất của tài khoản đang đăng nhập.</remarks>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string kind, CancellationToken ct)
    {
        if (kind is not ("dataset" or "corpus" or "report")) return BadRequest();
        return Ok(await db.Database.SqlQuery<Job>($"""
            SELECT job_id AS "Id", status AS "Status", processed AS "Processed", total AS "Total",
                   error AS "Error", created_at AS "Created"
            FROM background_job WHERE submitted_by = {User.GetUserId()} AND kind = {kind}
            ORDER BY job_id DESC LIMIT 20
            """).ToListAsync(ct));
    }

    /// <summary>Tải kết quả xuất dữ liệu.</summary>
    /// <remarks>Chỉ chủ sở hữu có quyền quản trị mới tải được tệp ZIP hoặc CSV sau khi tác vụ hoàn tất.</remarks>
    [HttpGet("{id:long}/download"), EnableRateLimiting("dataset-export")]
    public async Task<IActionResult> Download(long id, CancellationToken ct)
    {
        var key = await db.Database.SqlQuery<string>($"""
            SELECT file_key AS "Value" FROM background_job WHERE job_id = {id}
            AND submitted_by = {User.GetUserId()} AND kind <> 'import' AND status = 'Completed'
            """).SingleOrDefaultAsync(ct);
        if (key is null) return NotFound();
        var report = key.EndsWith(".csv", StringComparison.Ordinal);
        return File(await storage.OpenReadAsync(key, ct), report ? "text/csv" : "application/zip",
            $"export-{id}.{(report ? "csv" : "zip")}");
    }
}
