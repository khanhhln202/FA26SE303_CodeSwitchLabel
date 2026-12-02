BEGIN;

ALTER TABLE task
    ADD COLUMN recording_task_id BIGINT;

CREATE UNIQUE INDEX uq_task_review_recording_pair
    ON task (recording_task_id)
    WHERE recording_task_id IS NOT NULL AND task_type = 'review';

COMMIT;
