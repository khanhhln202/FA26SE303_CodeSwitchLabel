-- One pending proposal per script remains enforced by V9.
ALTER TABLE task ADD COLUMN report_root_task_id bigint UNIQUE REFERENCES task(task_id);
ALTER TABLE script_proposal ADD COLUMN assigned_reviewer_id bigint REFERENCES app_user(user_id);
CREATE TABLE script_report_occurrence (
    proposal_id bigint NOT NULL REFERENCES script_proposal(proposal_id) ON DELETE CASCADE,
    task_script_id bigint NOT NULL REFERENCES task_script(task_script_id) ON DELETE CASCADE,
    root_task_id bigint NOT NULL REFERENCES task(task_id),
    speaker_id bigint NOT NULL REFERENCES app_user(user_id),
    error_reason_id smallint NOT NULL REFERENCES script_error_reason(reason_id),
    comment text,
    created_at timestamptz NOT NULL,
    PRIMARY KEY (proposal_id, task_script_id)
);
CREATE INDEX ix_report_root ON script_report_occurrence(root_task_id, proposal_id);
CREATE INDEX ix_report_speaker ON script_report_occurrence(speaker_id, proposal_id);
INSERT INTO script_report_occurrence
SELECT p.proposal_id, s.task_script_id, coalesce(t.parent_task_id,t.task_id),
       p.proposer_id,p.error_reason_id,p.comment,p.created_at
FROM script_proposal p JOIN task_script s ON s.task_script_id=p.report_task_script_id
JOIN task t ON t.task_id=s.task_id
WHERE p.kind='report' AND p.error_reason_id IS NOT NULL;
