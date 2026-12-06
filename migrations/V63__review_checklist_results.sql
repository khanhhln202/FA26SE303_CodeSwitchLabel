BEGIN;

ALTER TABLE review
    ADD COLUMN checklist_version VARCHAR(32),
    ADD COLUMN checklist_results JSONB,
    ADD CONSTRAINT ck_review_checklist_pair CHECK (
        (checklist_version IS NULL AND checklist_results IS NULL) OR
        (checklist_version IS NOT NULL AND checklist_results IS NOT NULL)
    );

COMMIT;
