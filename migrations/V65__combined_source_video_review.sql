ALTER TYPE source_video_status ADD VALUE IF NOT EXISTS 'combined_in_review';

BEGIN;

ALTER TABLE source_video
    ADD COLUMN IF NOT EXISTS quality_checklist_version VARCHAR(32),
    ADD COLUMN IF NOT EXISTS quality_checklist_results JSONB;

ALTER TABLE source_video
    DROP CONSTRAINT IF EXISTS ck_source_video_quality_checklist_pair;
ALTER TABLE source_video
    ADD CONSTRAINT ck_source_video_quality_checklist_pair CHECK (
        (quality_checklist_version IS NULL AND quality_checklist_results IS NULL) OR
        (quality_checklist_version IS NOT NULL AND
         quality_checklist_results IS NOT NULL AND
         jsonb_typeof(quality_checklist_results) = 'object')
    );

ALTER TABLE source_video
    DROP CONSTRAINT IF EXISTS ck_source_video_claim;
ALTER TABLE source_video
    ADD CONSTRAINT ck_source_video_claim CHECK (
        status NOT IN ('transcript_in_review', 'label_in_review', 'combined_in_review')
        OR claimed_by IS NOT NULL
    );

ALTER TABLE source_segment
    ADD COLUMN IF NOT EXISTS label_suggestion_source VARCHAR(32),
    ADD COLUMN IF NOT EXISTS label_needs_review BOOLEAN NOT NULL DEFAULT TRUE;

UPDATE source_segment segment
SET label_needs_review = FALSE
FROM source_video video
WHERE video.source_video_id = segment.source_video_id
  AND (video.status = 'approved' OR segment.labels_reviewed_by IS NOT NULL);

COMMIT;
