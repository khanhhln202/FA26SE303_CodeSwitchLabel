BEGIN;

ALTER TABLE task
    ADD COLUMN contribution_task_id BIGINT;

ALTER TABLE task
    ADD CONSTRAINT ck_task_review_pair_source CHECK (
        (recording_task_id IS NULL AND contribution_task_id IS NULL)
        OR (task_type = 'review' AND NOT (recording_task_id IS NOT NULL AND contribution_task_id IS NOT NULL))
    );

CREATE UNIQUE INDEX uq_task_review_contribution_pair
    ON task (contribution_task_id)
    WHERE contribution_task_id IS NOT NULL;

COMMIT;
