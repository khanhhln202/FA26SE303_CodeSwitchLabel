CREATE INDEX IF NOT EXISTS idx_source_video_submitter_status
    ON source_video (submitted_by, status);
