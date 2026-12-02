BEGIN;

ALTER TABLE source_segment
    ADD COLUMN tagged_text TEXT;

COMMIT;
