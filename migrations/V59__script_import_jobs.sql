BEGIN;

CREATE TABLE script_import_job (
    job_id      BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    submitted_by BIGINT NOT NULL REFERENCES app_user(user_id),
    file_name   VARCHAR(255) NOT NULL,
    file_key    VARCHAR(1024) NOT NULL,
    batch_name  VARCHAR(200),
    domain      VARCHAR(64),
    wave_id     BIGINT,
    buffer_qty  INT,
    status      VARCHAR(16) NOT NULL DEFAULT 'Queued',
    total       INT NOT NULL DEFAULT 0,
    processed   INT NOT NULL DEFAULT 0,
    result_json JSONB,
    error       TEXT,
    created_at  TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at  TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT ck_script_import_job_status CHECK (status IN ('Queued', 'Processing', 'Completed', 'Failed')),
    CONSTRAINT ck_script_import_job_counts CHECK (total >= 0 AND processed >= 0 AND processed <= total),
    CONSTRAINT ck_script_import_job_buffer CHECK (buffer_qty IS NULL OR buffer_qty BETWEEN 0 AND 10000)
);

CREATE INDEX idx_script_import_job_owner_created ON script_import_job (submitted_by, created_at DESC);
CREATE INDEX idx_script_import_job_queue ON script_import_job (status, created_at) WHERE status = 'Queued';

COMMIT;
