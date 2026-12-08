BEGIN;

ALTER TABLE source_segment
    ADD COLUMN IF NOT EXISTS alignment JSONB;

CREATE TABLE IF NOT EXISTS learned_word (
    word        VARCHAR(64) PRIMARY KEY,
    vi_votes    INT NOT NULL DEFAULT 0 CHECK (vi_votes >= 0),
    en_votes    INT NOT NULL DEFAULT 0 CHECK (en_votes >= 0),
    name_votes  INT NOT NULL DEFAULT 0 CHECK (name_votes >= 0),
    updated_at  TIMESTAMPTZ NOT NULL DEFAULT now()
);

COMMIT;
