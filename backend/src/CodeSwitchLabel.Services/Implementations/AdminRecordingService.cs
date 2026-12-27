using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Repositories.Storage;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Services.Reviews;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchLabel.Services.Implementations;

/// <summary>
/// Bản ghi âm nhìn từ phía Admin. Dòng là MỘT CẶP (câu, Speaker); trạng thái cặp tính bằng
/// <see cref="ReviewRules.PairOutcome"/> — cùng nguồn luật với lịch sử Reviewer và Speaker.
/// </summary>
public class AdminRecordingService(
    CodeSwitchLabelDbContext db,
    IObjectStorage storage,
    ISystemConfigService config) : IAdminRecordingService
{
    private sealed record Pair(string ScriptId, long SpeakerId, DateTimeOffset Last,
        string Outcome, decimal Duration, DateTimeOffset Reviewed, string? Reviewers, string? CsId, string? ViId);

    // Pending legacy takes depend on live votes and the configured review threshold.
    // The common path uses the maintained latest pair without reading historical takes.
    private IQueryable<Pair> Pairs(int rounds, bool reviewDetails)
    {
        return db.Database.SqlQuery<Pair>($"""
            SELECT p.script_id AS "ScriptId", p.speaker_id AS "SpeakerId", p.last_at AS "Last",
                   p.duration AS "Duration", p.cs_id AS "CsId", p.vi_id AS "ViId",
                   CASE WHEN {reviewDetails} THEN coalesce((
                       SELECT max(rv.reviewed_at) FROM review rv
                       WHERE rv.recording_id IN (p.cs_id, p.vi_id)),p.last_at) ELSE p.last_at END AS "Reviewed",
                   CASE WHEN {reviewDetails} THEN (
                       SELECT string_agg(u.full_name, ' ') FROM review rv JOIN app_user u ON u.user_id=rv.reviewer_id
                       WHERE rv.recording_id IN (p.cs_id, p.vi_id)) END AS "Reviewers",
                   CASE WHEN 'rejected' IN (v.cs,v.vi) THEN 'Rejected'
                        WHEN 'qc_failed' IN (v.cs,v.vi) THEN 'QcFailed'
                        WHEN v.cs='approved' AND v.vi='approved' THEN 'Approved'
                        ELSE 'Pending' END AS "Outcome"
            FROM recording_pair_index p
            CROSS JOIN LATERAL (
                SELECT CASE WHEN p.cs_status='pending_review'
                            THEN effective_take_status(p.cs_id,p.cs_status,{rounds}) ELSE p.cs_status END AS cs,
                       CASE WHEN p.vi_status='pending_review'
                            THEN effective_take_status(p.vi_id,p.vi_status,{rounds}) ELSE p.vi_status END AS vi
            ) v
            """);
    }

    public async Task<RecordingSummary> SummaryAsync(CancellationToken ct)
    {
        var rounds = await config.GetIntAsync(ConfigKeys.ReviewRoundsRequired, ReviewRules.DefaultRoundsRequired, ct);
        var totals = await Pairs(rounds, false).Where(p => p.Outcome != "QcFailed")
            .GroupBy(p => p.Outcome).Select(g => new { Status = g.Key, Count = g.Count(), Duration = g.Sum(p => p.Duration) })
            .ToListAsync(ct);
        int Count(string status) => totals.FirstOrDefault(t => t.Status == status)?.Count ?? 0;
        return new(Count("Approved"), Count("Rejected"), Count("Pending"), totals.Sum(t => t.Duration));
    }

    public async Task<RecordingFilters> FiltersAsync(CancellationToken ct)
    {
        var speakers = await db.AppUsers.Where(u => db.Recordings.Any(r => r.SpeakerId == u.UserId))
            .Select(u => u.FullName.Trim()).Distinct().OrderBy(n => n).ToArrayAsync(ct);
        var domains = await db.Domains.Select(d => d.Code).OrderBy(d => d).ToListAsync(ct);
        return new(speakers, domains.Select(DomainName).Distinct().ToArray());
    }

    public async Task<PagedResult<AdminRecordingPairDto>> GetPairsAsync(
        PageRequest query, CancellationToken ct = default)
    {
        var roundsRequired = await config.GetIntAsync(ConfigKeys.ReviewRoundsRequired, ReviewRules.DefaultRoundsRequired, ct);
        var filter = query as PairSearch ?? new PairSearch();
        var terms = filter.Keywords?.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) ?? [];
        var pairs = Pairs(roundsRequired, terms.Length > 0 || filter.ReviewedFrom.HasValue || filter.ReviewedTo.HasValue);
        if (filter.HideQcFailed) pairs = pairs.Where(p => p.Outcome != "QcFailed");
        if (filter.PairStatus != null) pairs = pairs.Where(p => p.Outcome == filter.PairStatus);
        if (filter.ReviewedFrom is { } from) pairs = pairs.Where(p => p.Reviewed >= from.ToUniversalTime());
        if (filter.ReviewedTo is { } to) pairs = pairs.Where(p => p.Reviewed <= to.ToUniversalTime());
        if (filter.Speaker != null)
            pairs = pairs.Where(p => db.AppUsers.Any(u => u.UserId == p.SpeakerId && u.FullName.Trim() == filter.Speaker));
        if (filter.Topic != null)
        {
            var code = filter.Topic switch
            {
                "Công nghệ thông tin" => "ItTechnology", "Giáo dục" => "Education",
                "Hội thoại hàng ngày" => "DailyLife", _ => filter.Topic
            };
            pairs = pairs.Where(p => db.Scripts.Any(s => s.ScriptId == p.ScriptId && s.Domain == code));
        }
        foreach (var term in terms)
            pairs = pairs.Where(p => (p.ScriptId + "_" + p.SpeakerId.ToString()).ToLower().Contains(term)
                || (p.Reviewers ?? "").ToLower().Contains(term)
                || db.AppUsers.Any(u => u.UserId == p.SpeakerId && (u.FullName + " " + u.Email).ToLower().Contains(term))
                || db.Scripts.Any(s => s.ScriptId == p.ScriptId && (s.CsContent + " " + s.ViContent + " " +
                    (s.Domain == "ItTechnology" ? "Công nghệ thông tin" : s.Domain == "Education" ? "Giáo dục" :
                     s.Domain == "DailyLife" ? "Hội thoại hàng ngày" : s.Domain)).ToLower().Contains(term)));
        var total = await pairs.CountAsync(ct);
        var page = await pairs.OrderByDescending(x => x.Last)
            .ThenBy(x => x.ScriptId).ThenBy(x => x.SpeakerId)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(ct);

        if (page.Count == 0)
            return new PagedResult<AdminRecordingPairDto>([], query.Page, query.PageSize, total);

        // The pair index already chose the two latest IDs. Avoid loading historical takes
        // and unrelated combinations of scripts and speakers on the same page.
        var ids = page.SelectMany(p => new[] { p.CsId, p.ViId }).OfType<string>().ToArray();
        var rows = await db.Recordings.AsNoTracking()
            .Include(r => r.Script)
            .Include(r => r.Speaker)
            .Include(r => r.Task).ThenInclude(t => t!.Wave)
            .Include(r => r.Reviews).ThenInclude(v => v.Reviewer)
            .Include(r => r.Reviews).ThenInclude(v => v.RejectionReasons).ThenInclude(rr => rr.Reason)
            .Where(r => ids.Contains(r.RecordingId))
            .OrderByDescending(r => r.RecordedAt).ThenByDescending(r => r.RecordingId)
            .ToListAsync(ct);


        var wanted = page.Select(x => (x.ScriptId, x.SpeakerId)).ToHashSet();
        var rowsByPair = rows
            .Where(r => wanted.Contains((r.ScriptId, r.SpeakerId)))
            .ToLookup(r => (r.ScriptId, r.SpeakerId));

        var items = new List<AdminRecordingPairDto>(page.Count);
        foreach (var key in page)
        {
            var takes = rowsByPair[(key.ScriptId, key.SpeakerId)];
            if (!takes.Any()) continue;
            var cs = takes.FirstOrDefault(r => r.SentenceVariant == SentenceVariant.CodeSwitching);
            var vi = takes.FirstOrDefault(r => r.SentenceVariant == SentenceVariant.PureVietnamese);
            var both = new[] { cs, vi }.OfType<Recording>().ToArray();
            var take = both[0];
            var waveSource = both.FirstOrDefault(r => r.Task?.WaveId != null) ?? take;

            var csStatus = StatusOf(cs, roundsRequired);
            var viStatus = StatusOf(vi, roundsRequired);

            items.Add(new AdminRecordingPairDto(
                $"{key.ScriptId}_{key.SpeakerId}",
                [.. both.Select(r => r.RecordingId)],
                key.ScriptId,
                key.SpeakerId,
                take.Speaker.FullName,
                take.Speaker.Email,
                take.Script.CsContent,
                take.Script.ViContent,
                DomainName(take.Script.Domain),
                take.TaskId,
                take.Task?.Description,
                waveSource.Task?.WaveId,
                waveSource.Task?.Wave?.WaveName,
                cs?.RecordingId,
                vi?.RecordingId,
                await SignAsync(cs, ct),
                await SignAsync(vi, ct),
                cs?.DurationSec ?? vi?.DurationSec ?? 0,
                // Tổng thời lượng của CẶP hiện tại: chỉ hai take mới nhất, không cộng take đã bị thay.
                (cs?.DurationSec ?? 0) + (vi?.DurationSec ?? 0),
                ReviewRules.PairOutcome(csStatus, viStatus),
                csStatus,
                viStatus,
                // Phiếu của take mới nhất, CỦA CẢ HAI BIẾN THỂ, gộp lại rồi xếp theo RecordingId.
                // Take cũ đã bị thay thế nên không tính.
                //
                // Người hiển thị PHẢI tách lại theo RecordingId. Gộp chung vào một ô ba vòng là
                // sai: cặp có thể có bản vi đã đủ phiếu từ lâu trong khi bản cs vừa thu lại chưa
                // có phiếu nào, và màn hình sẽ trông như bản vừa thu đã được duyệt sẵn.
                [.. both
                    .SelectMany(r => r.Reviews)
                    .OrderBy(v => v.RecordingId)
                    .ThenBy(v => v.ReviewRound)
                    .Select(v => new AdminReviewDto(
                        v.ReviewRound, v.Decision.ToString(), ReviewDisplay.ReasonOf(v),
                        v.RecordingId, v.ReviewerId, v.Reviewer.FullName, v.ReviewedAt))],
                key.Last));
        }

        return new PagedResult<AdminRecordingPairDto>(items, query.Page, query.PageSize, total);
    }

    /// <summary>
    /// Trạng thái từng bản. Bản còn "chờ" được tính lại từ phiếu để khớp lịch sử Reviewer
    /// khi dữ liệu cũ chưa được trigger chốt.
    /// </summary>
    private static RecordingStatus? StatusOf(Recording? recording, int roundsRequired)
    {
        if (recording is null) return null;
        return recording.Status == RecordingStatus.PendingReview
            ? ReviewRules.Outcome(recording.Reviews.Select(v => v.Decision).ToArray(), roundsRequired)
                ?? RecordingStatus.PendingReview
            : recording.Status;
    }

    /// <summary>Link nghe tạm; hỏng thì để null chứ không làm hỏng cả trang.</summary>
    private async Task<string?> SignAsync(Recording? rec, CancellationToken ct)
    {
        if (rec is null) return null;
        try
        {
            var key = storage.GetObjectKey(rec.CloudLink);
            return key is null ? null : (await storage.GetDownloadUrlAsync(key, ct)).Url;
        }
        catch { return null; }
    }

    private static string DomainName(string domain) => domain switch
    {
        "ItTechnology" => "Công nghệ thông tin",
        "Education" => "Giáo dục",
        "DailyLife" => "Hội thoại hàng ngày",
        // Chủ đề tự tạo: dùng code làm nhãn cho tới khi FE đọc tên từ /api/config/topics.
        _ => domain,
    };
}
