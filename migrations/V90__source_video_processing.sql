ALTER TABLE source_video
    ADD COLUMN IF NOT EXISTS processing_token uuid,
    ADD COLUMN IF NOT EXISTS heartbeat_at timestamptz,
    ADD COLUMN IF NOT EXISTS next_retry_at timestamptz;

CREATE INDEX IF NOT EXISTS idx_source_video_recent ON source_video (created_at DESC, source_video_id DESC);
COMMENT ON TABLE background_job IS 'CodeSwitchLabel baseline V90';
