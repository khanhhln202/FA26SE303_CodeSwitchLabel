// Map TaskVideoDto từ BE (GET /api/tasks/{id}/videos) sang định dạng UI VIDEO_STATUS
function mapBackendVideoStatus(rawStatus) {
  const st = String(rawStatus || "");
  if (st === "Reviewed" || st === "Approved") return "Approved";
  if (st === "InReview" || st === "TranscriptApproved") return "InReview";
  return "ReadyForReview";
}

export function normalizeTaskVideos(rawVideos = []) {
  return rawVideos
    .filter((v) => v.status !== "Reassigned" && v.status !== "Cancelled")
    .map((v, idx) => {
      const durationSec = Number(v.durationSec ?? v.duration ?? 0);
      const sentenceCount = Number(v.segmentCount ?? v.sentenceCount ?? v.scriptCount ?? (durationSec > 0 ? Math.round(durationSec / 13) : 0));
      const reviewerId = v.transcriptReviewerUserId ?? v.reviewerUserId ?? v.reviewerId ?? v.labelsReviewerUserId ?? null;
      const reviewerName = v.transcriptReviewerName ?? v.reviewerName ?? v.labelsReviewerName ?? null;
      return {
        ...v,
        sourceVideoId: Number(v.sourceVideoId ?? v.videoId ?? v.id ?? idx + 1),
        title: v.title || v.videoTitle || v.name || `Video #${v.sourceVideoId ?? v.videoId ?? v.id ?? idx + 1}`,
        durationSec,
        sentenceCount,
        reviewerId: reviewerId != null ? Number(reviewerId) : null,
        reviewerName,
        status: mapBackendVideoStatus(v.status),
      };
    });
}
