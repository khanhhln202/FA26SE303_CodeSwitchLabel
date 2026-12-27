-- Older consolidated installs omitted the segment reviewer fields from V49.
ALTER TABLE source_segment
    ADD COLUMN IF NOT EXISTS transcript_reviewed_by bigint REFERENCES app_user(user_id) ON DELETE SET NULL,
    ADD COLUMN IF NOT EXISTS labels_reviewed_by bigint REFERENCES app_user(user_id) ON DELETE SET NULL;

-- Rename in place: preserve identity sequence, foreign keys, payloads and job history.
ALTER TABLE script_import_job RENAME TO background_job;
COMMENT ON TABLE background_job IS 'CodeSwitchLabel baseline V82';
ALTER TABLE background_job
    ADD COLUMN kind text NOT NULL DEFAULT 'import' CHECK (kind IN ('import','dataset','corpus','report')),
    ADD COLUMN request jsonb,
    ADD COLUMN attempts integer NOT NULL DEFAULT 0 CHECK (attempts >= 0),
    ADD COLUMN available_at timestamptz NOT NULL DEFAULT now(),
    ADD COLUMN claim_id uuid,
    ADD CONSTRAINT job_payload CHECK (kind = 'import' OR request IS NOT NULL),
    ADD CONSTRAINT job_claim CHECK (kind = 'import' OR (status = 'Processing') = (claim_id IS NOT NULL));

-- Automatically updatable. Import recovery and payload cleanup must never see exports.
CREATE VIEW script_import_job AS
SELECT initial_wave_version, job_id, submitted_by, file_name, file_key, batch_name,
       domain, wave_id, buffer_qty, status, total, processed, result_json, error, created_at, updated_at,
       attempts, available_at, claim_id
FROM background_job WHERE kind = 'import' WITH CASCADED CHECK OPTION;

CREATE INDEX background_job_ready ON background_job(kind, available_at, job_id)
    WHERE status = 'Queued';
CREATE INDEX background_job_running ON background_job(kind) WHERE status = 'Processing';
CREATE INDEX background_job_history ON background_job(submitted_by, kind, job_id DESC);
CREATE INDEX task_video_review_queue ON task_video(reviewer_user_id, labels_reviewer_user_id, task_id, source_video_id)
    WHERE status IN ('queued','in_review');
CREATE INDEX task_script_progress ON task_script(task_id, assignee_user_id, script_id) INCLUDE (status);
CREATE INDEX recording_speaker_history ON recording(speaker_id, recorded_at DESC, recording_id);
CREATE INDEX recording_approved_pairs ON recording(speaker_id, script_id, sentence_variant)
    INCLUDE (recording_id) WHERE status = 'approved';
CREATE INDEX recording_latest_variant ON recording(speaker_id, script_id, sentence_variant, recorded_at DESC, recording_id DESC)
    INCLUDE (status, duration_sec);
