CREATE TABLE review_pair_slot (
    task_id BIGINT NOT NULL REFERENCES task(task_id) ON DELETE CASCADE,
    reviewer_id BIGINT NOT NULL REFERENCES app_user(user_id) ON DELETE CASCADE,
    speaker_id BIGINT NOT NULL REFERENCES app_user(user_id) ON DELETE CASCADE,
    script_id VARCHAR(16) NOT NULL REFERENCES script(script_id) ON DELETE CASCADE,
    PRIMARY KEY (task_id, reviewer_id, speaker_id, script_id)
);
CREATE INDEX idx_review_pair_slot_pair ON review_pair_slot(task_id, speaker_id, script_id);
