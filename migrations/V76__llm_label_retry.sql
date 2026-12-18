CREATE TABLE IF NOT EXISTS llm_model_health (
    identity_hash text PRIMARY KEY,
    failed_at timestamptz NOT NULL,
    retry_at timestamptz,
    reason text NOT NULL
);

-- Each segment has only one next step. The row is removed once that step finishes.
CREATE TABLE IF NOT EXISTS llm_label_retry (
    source_segment_id bigint PRIMARY KEY REFERENCES source_segment(source_segment_id) ON DELETE CASCADE,
    stage text NOT NULL CHECK (stage IN ('initial','crossCheck')),
    input_hash text NOT NULL,
    next_attempt_at timestamptz NOT NULL,
    attempts integer NOT NULL DEFAULT 0,
    last_error text NOT NULL,
    lease_id uuid,
    lease_until timestamptz
);
CREATE INDEX IF NOT EXISTS ix_llm_label_retry_due ON llm_label_retry(next_attempt_at,source_segment_id);
