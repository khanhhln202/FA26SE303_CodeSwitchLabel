BEGIN;

ALTER TABLE source_segment
    ADD COLUMN IF NOT EXISTS transcript_reviewed_by BIGINT REFERENCES app_user(user_id) ON DELETE SET NULL,
    ADD COLUMN IF NOT EXISTS labels_reviewed_by BIGINT REFERENCES app_user(user_id) ON DELETE SET NULL;

UPDATE source_video
SET status = CASE status
        WHEN 'transcript_in_review' THEN 'ready_for_transcript_review'::source_video_status
        WHEN 'label_in_review' THEN 'ready_for_label_review'::source_video_status
    END,
    claimed_by = NULL,
    claim_expires_at = NULL,
    updated_at = now()
WHERE status IN ('transcript_in_review', 'label_in_review')
  AND claim_expires_at <= now();

UPDATE task_video tv
SET status = 'queued'
FROM source_video video
WHERE tv.source_video_id = video.source_video_id
  AND tv.status = 'in_review'
  AND video.status IN ('ready_for_transcript_review', 'ready_for_label_review');

UPDATE source_video
SET claim_expires_at = NULL
WHERE status IN ('transcript_in_review', 'label_in_review')
  AND claimed_by IS NOT NULL;

ALTER TABLE source_video
    DROP CONSTRAINT IF EXISTS ck_source_video_claim;
ALTER TABLE source_video
    ADD CONSTRAINT ck_source_video_claim CHECK (
        status NOT IN ('transcript_in_review', 'label_in_review')
        OR claimed_by IS NOT NULL);

COMMIT;
