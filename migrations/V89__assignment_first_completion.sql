-- Existing completions have no reliable transition time.
ALTER TABLE task_assignment ADD COLUMN IF NOT EXISTS first_completed_at TIMESTAMPTZ;
COMMENT ON TABLE background_job IS 'CodeSwitchLabel baseline V89';
