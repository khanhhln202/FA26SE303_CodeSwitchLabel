using System.Security.Cryptography;
using System.Text;
using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchLabel.Services.Implementations;

public partial class SourceVideoService
{
    private static string InputHash(SourceSegment segment) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(segment.Text)));

    // Each worker iteration runs in a fresh scope. Never hold a row lock during inference.
    public async Task<bool> RetryPendingLabelsAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var lease = Guid.NewGuid();
        List<LabelRetry> jobs;
        long videoId;
        string? version;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            jobs = await db.Set<LabelRetry>().FromSqlInterpolated($"""
                WITH first_due AS (
                    SELECT s.source_video_id, s.source_segment_id, length(s.text) > 1000 AS is_long, r.stage
                    FROM llm_label_retry r
                    JOIN source_segment s USING(source_segment_id)
                    JOIN source_video v ON v.source_video_id=s.source_video_id
                    WHERE r.next_attempt_at <= {now} AND (r.lease_until IS NULL OR r.lease_until <= {now})
                      AND NOT EXISTS (
                          SELECT 1 FROM source_segment busy JOIN llm_label_retry leased USING(source_segment_id)
                          WHERE busy.source_video_id=s.source_video_id AND leased.lease_until > {now})
                    ORDER BY r.next_attempt_at,r.source_segment_id LIMIT 1 FOR UPDATE OF v SKIP LOCKED
                )
                SELECT r.* FROM llm_label_retry r
                JOIN source_segment s USING(source_segment_id)
                JOIN first_due f ON f.source_video_id=s.source_video_id AND f.stage=r.stage
                WHERE r.next_attempt_at <= {now} AND (r.lease_until IS NULL OR r.lease_until <= {now})
                  AND (s.source_segment_id=f.source_segment_id OR (NOT f.is_long AND length(s.text)<=1000))
                ORDER BY r.next_attempt_at,r.source_segment_id LIMIT 16 FOR UPDATE OF r SKIP LOCKED
                """).AsTracking().ToListAsync(ct);
            if (jobs.Count == 0) return false;
            // first_due holds the video lock until commit. Snapshot before reading any labels.
            var firstId = jobs[0].SourceSegmentId;
            videoId = await db.SourceSegments.Where(s => s.SourceSegmentId == firstId)
                .Select(s => s.SourceVideoId).SingleAsync(ct);
            version = await ReadReviewVersionAsync(videoId, ct);
            foreach (var job in jobs)
            {
                job.LeaseId = lease;
                job.LeaseUntil = now.AddMinutes(12);
            }
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        var ids = jobs.Select(j => j.SourceSegmentId).ToArray();
        var segments = await db.SourceSegments.AsTracking().Where(s => ids.Contains(s.SourceSegmentId))
            .OrderBy(s => s.Position).ToListAsync(ct);
        if (segments.Count == 0) return true;
        var status = await db.SourceVideos.Where(v => v.SourceVideoId == videoId)
            .Select(v => v.Status).SingleOrDefaultAsync(ct);
        var active = new List<SourceSegment>();
        foreach (var segment in segments)
        {
            var job = segment.PendingRetry!;
            // An initial retry only fills a gap. A stale job must never replace a
            // suggestion or an edit that arrived after the original model failure.
            if (segment.LabelsReviewedBy is not null || segment.LabelSuggestionSource == "reviewer" ||
                (job.Stage == "initial" && (!string.IsNullOrWhiteSpace(segment.TaggedText) ||
                 segment.Alignment is not null || segment.LabelSuggestionSource is not null)) ||
                job.InputHash != InputHash(segment) || status is SourceVideoStatus.Approved or SourceVideoStatus.Failed)
            {
                db.Remove(job);
                continue;
            }
            job.LeaseId = null;
            job.LeaseUntil = null;
            job.NextAttemptAt = now.AddSeconds(30);
            if (status is SourceVideoStatus.ReadyForTranscriptReview or SourceVideoStatus.ReadyForLabelReview
                or SourceVideoStatus.LabelInReview or SourceVideoStatus.CombinedInReview)
                active.Add(segment);
        }

        if (active.Count > 0 && await labeling.BlockedUntilAsync(jobs[0].Stage, now, ct) is { } until)
        {
            foreach (var segment in active)
            {
                segment.PendingRetry!.NextAttemptAt = until;
                segment.PendingRetry.LastError = "no_available_model";
            }
        }
        else if (active.Count > 0)
        {
            foreach (var segment in active) segment.PendingRetry!.Attempts++;
            using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            await SuggestSegmentLabelsAsync(active, ct, retry: true, background: true, workerBudget: budget.Token);
        }

        await using var write = await db.Database.BeginTransactionAsync(ct);
        var rows = await db.Database.SqlQuery<string>($"""
            SELECT xmin::text AS "Value" FROM source_video WHERE source_video_id={videoId} FOR UPDATE
            """).ToListAsync(ct);
        if (rows.Count != 1 || rows[0] != version || clock.GetUtcNow() >= now.AddMinutes(12))
            return true;
        // LeaseId is an EF concurrency token, including on deletion of completed jobs.
        if (db.ChangeTracker.Entries<SourceSegment>().Any(e => e.State == EntityState.Modified))
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE source_video SET updated_at=now() WHERE source_video_id={videoId}", ct);
        await db.SaveChangesAsync(ct);
        await write.CommitAsync(ct);
        return true;
    }
}
