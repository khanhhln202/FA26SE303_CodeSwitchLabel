ALTER TABLE task ADD COLUMN IF NOT EXISTS start_date DATE;
ALTER TYPE task_type ADD VALUE IF NOT EXISTS 'video';

DO $$ BEGIN
    CREATE TYPE task_video_status AS ENUM ('queued','in_review','reviewed','reassigned','cancelled');
EXCEPTION WHEN duplicate_object THEN NULL;
END $$;

CREATE TABLE IF NOT EXISTS task_video (
    task_id BIGINT NOT NULL REFERENCES task(task_id) ON DELETE CASCADE,
    source_video_id BIGINT NOT NULL REFERENCES source_video(source_video_id) ON DELETE RESTRICT,
    reviewer_user_id BIGINT REFERENCES app_user(user_id),
    status task_video_status NOT NULL DEFAULT 'queued',
    included_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    PRIMARY KEY (task_id, source_video_id)
);

CREATE UNIQUE INDEX IF NOT EXISTS uq_active_task_video
    ON task_video (source_video_id)
    WHERE status IN ('queued','in_review');
