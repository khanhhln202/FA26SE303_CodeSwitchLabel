ALTER TABLE task_script
    ADD COLUMN IF NOT EXISTS pronunciation_flagged boolean NOT NULL DEFAULT false;
