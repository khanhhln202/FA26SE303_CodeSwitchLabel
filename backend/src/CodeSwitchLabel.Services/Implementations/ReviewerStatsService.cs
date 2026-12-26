using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Repositories.Storage;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Services.Reviews;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchLabel.Services.Implementations;

public class ReviewerStatsService(
    CodeSwitchLabelDbContext db,
    IObjectStorage storage,
    ISystemConfigService config) : IReviewerStatsService
{
    public async Task<ReviewerTotalsDto> GetTotalsAsync(long reviewerId, CancellationToken ct = default)
    {
        var counts = await db.Reviews.Where(v => v.ReviewerId == reviewerId)
            .GroupBy(v => v.Decision)
            .Select(g => new { Decision = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Decision, x => x.Count, ct);
        return new ReviewerTotalsDto(counts.GetValueOrDefault(ReviewDecision.Approved),
            counts.GetValueOrDefault(ReviewDecision.Rejected));
    }

    public async Task<IReadOnlyList<RejectReasonStatDto>> GetRejectReasonsAsync(
        long reviewerId, CancellationToken ct = default)
    {
        var rows = await db.Reviews.AsNoTracking()
            .Where(v => v.ReviewerId == reviewerId && v.Decision == ReviewDecision.Rejected)
            .SelectMany(v => v.RejectionReasons.Select(rr => rr.Reason.Category))
            .GroupBy(c => c)
            .Select(g => new { Category = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        var total = rows.Sum(x => x.Count);
        if (total == 0) return [];

        return [.. rows
            .OrderByDescending(x => x.Count)
            .Select(x => new RejectReasonStatDto(
                CategoryLabel(x.Category),
                Math.Round(100.0 * x.Count / total, 1),
                $"{x.Count} lần"))];
    }

    public async Task<IReadOnlyList<TopRejectedSentenceDto>> GetTopRejectedSentencesAsync(
        long reviewerId, int limit, CancellationToken ct = default)
    {
        var rejected = RejectedBy(reviewerId);
        var ids = rejected.GroupBy(v => v.Recording!.ScriptId)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key)
            .Select(g => g.Key).Take(Math.Clamp(limit, 1, 20));
        var rows = await rejected.Where(v => ids.Contains(v.Recording!.ScriptId))
            .Include(v => v.RejectionReasons).ThenInclude(rr => rr.Reason)
            .Include(v => v.Recording).ThenInclude(r => r!.Script).ThenInclude(s => s.Words)
            .Include(v => v.Task)
            .AsSplitQuery().OrderByDescending(v => v.ReviewedAt).ToListAsync(ct);

        return [.. rows
            .GroupBy(v => v.Recording!.ScriptId)
            .Select(g =>
            {
                var script = g.First().Recording!.Script;
                var breakdown = Breakdown(g);

                return new TopRejectedSentenceDto(
                    script.ScriptId,
                    CodeSwitchText.Strip(script.CsContent),
                    CodeSwitchText.Strip(script.ViContent),
                    [.. script.Words.OrderBy(w => w.WordPosition).Select(w => w.EnWord).Distinct()],
                    g.First().Task?.Description,
                    g.Count(),
                    breakdown,
                    g.Select(v => v.Comment).FirstOrDefault(c => !string.IsNullOrWhiteSpace(c)));
            })
            .OrderByDescending(x => x.Count)];
    }

    public async Task<IReadOnlyList<TopRejectedSpeakerDto>> GetTopRejectedSpeakersAsync(
        long reviewerId, int limit, CancellationToken ct = default)
    {
        var rejected = RejectedBy(reviewerId);
        var ids = rejected.GroupBy(v => v.Recording!.SpeakerId)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key)
            .Select(g => g.Key).Take(Math.Clamp(limit, 1, 20));
        var rows = await rejected.Where(v => ids.Contains(v.Recording!.SpeakerId))
            .Include(v => v.RejectionReasons).ThenInclude(rr => rr.Reason)
            .Include(v => v.Recording).ThenInclude(r => r!.Speaker)
            .OrderByDescending(v => v.ReviewedAt).ToListAsync(ct);

        return [.. rows
            .GroupBy(v => v.Recording!.SpeakerId)
            .Select(g =>
            {
                var breakdown = Breakdown(g);

                return new TopRejectedSpeakerDto(
                    g.Key,
                    g.First().Recording!.Speaker.FullName,
                    g.Count(),
                    breakdown.FirstOrDefault()?.Category,
                    breakdown,
                    g.Select(v => v.Comment).FirstOrDefault(c => !string.IsNullOrWhiteSpace(c)));
            })
            .OrderByDescending(x => x.Count)];
    }

    private IQueryable<Review> RejectedBy(long reviewerId) => db.Reviews.AsNoTracking()
        .Where(v => v.ReviewerId == reviewerId && v.Decision == ReviewDecision.Rejected);

    private static List<CategoryBreakdownDto> Breakdown(IEnumerable<Review> reviews) =>
        reviews.SelectMany(v => v.RejectionReasons.Select(rr => rr.Reason.Category))
            .GroupBy(c => c).Select(g => new CategoryBreakdownDto(CategoryLabel(g.Key), g.Count()))
            .OrderByDescending(x => x.Count).ToList();

    public async Task<PagedResult<ReviewerHistoryItemDto>> GetHistoryAsync(
        long reviewerId, ReviewerHistoryQuery query, CancellationToken ct = default)
    {
        var q = db.Reviews.AsNoTracking().Where(v => v.ReviewerId == reviewerId);

        if (query.TaskId.HasValue) q = q.Where(v => v.TaskId == query.TaskId.Value);

        if (!string.IsNullOrWhiteSpace(query.Status)
            && Enum.TryParse<RecordingStatus>(query.Status.Trim(), true, out var status))
        {
            q = q.Where(v => v.Recording!.Status == status);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var needle = query.Search.Trim();
            q = q.Where(v => v.RecordingId.Contains(needle)
                || v.Recording!.ScriptId.Contains(needle)
                || v.Recording!.Script.CsContent.Contains(needle)
                || v.Recording!.Speaker.FullName.Contains(needle));
        }

        var pairs = q
            .GroupBy(v => new { v.Recording!.ScriptId, v.Recording.SpeakerId })
            .Select(g => new
            {
                g.Key.ScriptId, g.Key.SpeakerId,
                LastReviewedAt = g.Max(v => v.ReviewedAt),
                HasReject = g.Max(v => v.Decision == ReviewDecision.Rejected ? 1 : 0)
            });

        var total = await pairs.CountAsync(ct);
        var sort = query.ToSort<ReviewSortField>();

        // chỉ ba cột của cặp là sắp xếp được TRƯỚC khi cắt trang. Trạng thái của
        // cặp gộp từ hai bản nên phải TÍNH RA sau đó — cùng lý do với SpeakerPairSortField.
        var ordered = sort.Field switch
        {
            ReviewSortField.ReviewedAt => sort.Descending
                ? pairs.OrderByDescending(x => x.LastReviewedAt)
                : pairs.OrderBy(x => x.LastReviewedAt),
            ReviewSortField.Decision => sort.Descending
                ? pairs.OrderByDescending(x => x.HasReject)
                : pairs.OrderBy(x => x.HasReject),
            ReviewSortField.ScriptId => sort.Descending
                ? pairs.OrderByDescending(x => x.ScriptId)
                : pairs.OrderBy(x => x.ScriptId),
            _ => pairs.OrderByDescending(x => x.LastReviewedAt)
        };

        var page = await ordered
            .ThenBy(x => x.ScriptId).ThenBy(x => x.SpeakerId)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync(ct);

        if (page.Count == 0) return new([], query.Page, query.PageSize, total);

        // Use only the exact pairs on this page, including when several speakers share a script.
        var scriptIds = page.Select(p => p.ScriptId).ToArray();
        var speakerIds = page.Select(p => p.SpeakerId).ToArray();
        var latestIds = db.Database.SqlQuery<string>($"""
            SELECT DISTINCT ON (r.script_id, r.speaker_id, r.sentence_variant) r.recording_id AS "Value"
            FROM recording r
            JOIN unnest({scriptIds}::text[], {speakerIds}::bigint[]) AS p(script_id, speaker_id)
              ON p.script_id = r.script_id AND p.speaker_id = r.speaker_id
            ORDER BY r.script_id, r.speaker_id, r.sentence_variant,
                     (r.status IN ('pending_review', 'approved')) DESC, r.recorded_at DESC, r.recording_id DESC
            """);

        // Cùng tham số mà ReviewService và trigger trg_review_majority đọc.
        var soVongCan = await config.GetIntAsync(
            ConfigKeys.ReviewRoundsRequired, ReviewRules.DefaultRoundsRequired, ct);

        var rows = await db.Recordings.AsNoTracking()
            .Include(r => r.Script)
            .Include(r => r.Speaker)
            .Include(r => r.Task)
            .Include(r => r.Reviews).ThenInclude(v => v.RejectionReasons).ThenInclude(rr => rr.Reason)
            .Where(r => latestIds.Contains(r.RecordingId))
            .ToListAsync(ct);

        // Mỗi biến thể lấy lần thu mới nhất; link nghe cấp sau khi đã lấy đủ dòng, và mỗi
        // bản một lần gọi kho lưu trữ — bản trỏ sang kho khác thì để null chứ không làm
        // hỏng cả dòng lịch sử.
        var rowsByScript = rows.ToLookup(r => (r.ScriptId, r.SpeakerId));
        var items = new List<ReviewerHistoryItemDto>(page.Count);

        // Dựng dòng theo đúng thứ tự đã cắt trang, KHÔNG theo thứ tự của `rows` — `rows` xếp
        // theo thời điểm thu, nên `?sort=decision` hay `?sort=scriptId` sẽ trả về thứ tự khác
        // hẳn thứ tự client yêu cầu.
        foreach (var pair in page)
        {
            var takes = rowsByScript[(pair.ScriptId, pair.SpeakerId)];
            var cs = takes.FirstOrDefault(r => r.SentenceVariant == SentenceVariant.CodeSwitching);
            var vi = takes.FirstOrDefault(r => r.SentenceVariant == SentenceVariant.PureVietnamese);

            // Cặp có mặt trong lịch sử nghĩa là tôi đã duyệt một bản của nó, nên chắc chắn có ít nhất một bản.
            var take = (cs ?? vi)!;
            var both = new[] { cs, vi }.OfType<Recording>().ToArray();
            // Migration V11 chốt trạng thái trong database. Tính thêm kết quả từ các phiếu
            // để lịch sử vẫn hiện đúng cho bản cũ chưa được trigger chốt lại.
            var statusOf = (Recording recording) => recording.Status == RecordingStatus.PendingReview
                ? ReviewRules.Outcome(
                    recording.Reviews.Select(review => review.Decision).ToArray(), soVongCan)
                    ?? RecordingStatus.PendingReview
                : recording.Status;
            var csStatus = cs is null ? (RecordingStatus?)null : statusOf(cs);
            var viStatus = vi is null ? (RecordingStatus?)null : statusOf(vi);
            var pairStatus = ReviewRules.PairOutcome(csStatus, viStatus);

            items.Add(new ReviewerHistoryItemDto(
                pair.ScriptId,
                take.SpeakerId,
                take.Speaker.FullName,
                take.Task?.Description,
                take.Script.CsContent,
                ScriptPairRules.SafeStrip(take.Script.CsContent),
                take.Script.ViContent,
                ScriptPairRules.SafeStrip(take.Script.ViContent),
                cs?.RecordingId,
                vi?.RecordingId,
                await SignAsync(cs, ct),
                await SignAsync(vi, ct),
                cs?.DurationSec ?? vi?.DurationSec ?? 0,
                (pair.HasReject == 1 ? ReviewDecision.Rejected : ReviewDecision.Approved).ToString(),
                // Có bản bị từ chối thì cả cặp từ chối; cả hai đạt thì cặp đạt.
                pairStatus,
                pair.LastReviewedAt,
                // Lịch sử chỉ hiện cặp mà người xem ĐÃ có phiếu (query lọc ReviewerId ở trên),
                // nên sau khi đã bỏ phiếu thì được xem đủ phiếu của cả hai bản — kể cả khi
                // cặp chưa chốt. Màn hình duyệt đang hoạt động vẫn mù hoàn toàn; chỗ này chỉ
                // là lịch sử sau khi phiếu của mình đã ghi.
                //
                // Giữ đủ lượt của CẢ HAI bản, mỗi lượt kèm recordingId: gom theo số vòng rồi
                // lấy một dòng sẽ làm lượt vòng 1 của bản vi bị lượt vòng 1 của bản cs nuốt mất.
                [.. both
                    .SelectMany(r => r.Reviews.AsEnumerable())
                    .OrderBy(v => v.RecordingId)
                    .ThenBy(v => v.ReviewRound)
                    .Select(v => new HistoryReviewDto(
                        v.ReviewRound, v.Decision.ToString(), ReviewDisplay.ReasonOf(v),
                        v.RecordingId, v.ReviewedAt))],
                both.Length > 0 ? both.Min(r => r.Reviews.Count) : 0,
                soVongCan,
                // Trạng thái RIÊNG của từng bản — xem ghi chú ở lịch sử ghi âm của Speaker.
                csStatus,
                viStatus));
        }

        return new PagedResult<ReviewerHistoryItemDto>(items, query.Page, query.PageSize, total);
    }

    public async Task<PagedResult<ReviewerScriptHistoryItemDto>> GetScriptHistoryAsync(
        long reviewerId, ReviewerScriptHistoryQuery query, CancellationToken ct = default)
    {
        var q = db.Set<ScriptReview>().AsNoTracking()
            .Include(r => r.Script).ThenInclude(s => s.Words)
            .Include(r => r.Script).ThenInclude(s => s.Creator)
            .Include(r => r.ErrorReason)
            .Where(r => r.UserId == reviewerId);

        if (!string.IsNullOrWhiteSpace(query.Kind))
        {
            var kind = query.Kind.Trim().ToLowerInvariant();
            q = kind switch
            {
                "edit" => q.Where(r => r.Action == ScriptReviewAction.Edited),
                "report" => q.Where(r => r.Action == ScriptReviewAction.Rejected),
                "contribution" => q.Where(r => r.Action == ScriptReviewAction.Accepted),
                _ => q
            };
        }

        if (!string.IsNullOrWhiteSpace(query.Status)
            && Enum.TryParse<ScriptStatus>(query.Status.Trim(), true, out var status))
        {
            q = q.Where(r => r.Script.Status == status);
        }

        var domain = ParseCategory(query.Category);
        if (domain is not null) q = q.Where(r => r.Script.Domain == domain);

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var needle = query.Search.Trim();
            q = q.Where(r => r.ScriptId.Contains(needle)
                || r.Script.CsContent.Contains(needle)
                || r.Script.ViContent.Contains(needle));
        }

        var total = await q.CountAsync(ct);

        var sort = query.ToSort<ScriptReviewSortField>();

        // nhánh cuối là thứ tự cũ (lượt duyệt mới nhất trước).
        var ordered = sort.Field switch
        {
            ScriptReviewSortField.ReviewedAt => sort.Descending
                ? q.OrderByDescending(r => r.ReviewedAt)
                : q.OrderBy(r => r.ReviewedAt),
            ScriptReviewSortField.Action => sort.Descending
                ? q.OrderByDescending(r => r.Action)
                : q.OrderBy(r => r.Action),
            ScriptReviewSortField.Status => sort.Descending
                ? q.OrderByDescending(r => r.Script.Status)
                : q.OrderBy(r => r.Script.Status),
            ScriptReviewSortField.Domain => sort.Descending
                ? q.OrderByDescending(r => r.Script.Domain)
                : q.OrderBy(r => r.Script.Domain),
            _ => q.OrderByDescending(r => r.ReviewedAt)
        };

        var rows = await ordered
            .ThenBy(r => r.ScriptReviewId)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync(ct);

        var items = rows.Select(r => new ReviewerScriptHistoryItemDto(
            r.ScriptId,
            r.Action switch
            {
                ScriptReviewAction.Edited => "edit",
                ScriptReviewAction.Rejected => "report",
                _ => "contribution"
            },
            DomainName(r.Script.Domain),
            r.Script.CsContent,
            ScriptPairRules.SafeStrip(r.Script.CsContent),
            r.Script.ViContent,
            ScriptPairRules.SafeStrip(r.Script.ViContent),
            // Từ tiếng Anh kèm nghĩa tiếng Việt — cùng dạng với lịch sử đóng góp của Speaker.
            [.. r.Script.Words.OrderBy(w => w.WordPosition).Select(w => new AlignmentItem
            {
                Source = w.EnWord,
                SourceLang = "en",
                Target = w.ViWord,
                TargetLang = "vi",
                Relation = w.Relation == ScriptWordRelation.ProperNoun ? "proper_noun" : "semantic_equivalent"
            })],
            r.Script.CreatedBy,
            r.Script.Creator.FullName,
            r.Action.ToString(),
            r.ErrorReason?.Description ?? r.ErrorReason?.ReasonCode,
            r.Comment,
            r.Script.Status.ToString(),
            r.ReviewedAt)).ToList();

        return new PagedResult<ReviewerScriptHistoryItemDto>(items, query.Page, query.PageSize, total);
    }

    /// <summary>Link nghe tạm của một bản ghi; hỏng thì để null chứ không làm hỏng cả dòng lịch sử.</summary>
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

    private static string CategoryLabel(RejectionCategory category) => category switch
    {
        RejectionCategory.Pronunciation => "Phát âm sai (Code-Switching)",
        RejectionCategory.AudioQuality => "Tạp âm / Tiếng ồn môi trường",
        RejectionCategory.Content => "Đọc thiếu / Sai văn bản",
        _ => "Khác",
    };

    private static string DomainName(string domain) => domain switch
    {
        "ItTechnology" => "Công nghệ thông tin",
        "Education" => "Giáo dục",
        "DailyLife" => "Hội thoại hàng ngày",
        // Chủ đề tự tạo: dùng code làm nhãn cho tới khi FE đọc tên từ /api/config/topics.
        _ => domain,
    };

    private static string? ParseCategory(string? category)
    {
        if (string.IsNullOrWhiteSpace(category)) return null;
        var c = category.Trim().ToLowerInvariant();
        if (c.Contains("công nghệ") || c.Contains("information") || c.Contains("it")) return "ItTechnology";
        if (c.Contains("giáo dục") || c.Contains("education")) return "Education";
        if (c.Contains("hàng ngày") || c.Contains("daily") || c.Contains("hội thoại")) return "DailyLife";
        return null;
    }
}
