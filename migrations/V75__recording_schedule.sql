ALTER TABLE task
    ADD COLUMN IF NOT EXISTS recording_until timestamptz,
    ADD COLUMN IF NOT EXISTS review_until timestamptz,
    ADD COLUMN IF NOT EXISTS retake_until timestamptz,
    ADD COLUMN IF NOT EXISTS final_review_until timestamptz;
