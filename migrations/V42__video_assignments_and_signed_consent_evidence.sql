BEGIN;

ALTER TABLE source_video
    ADD COLUMN IF NOT EXISTS transcript_assigned_to BIGINT REFERENCES app_user(user_id),
    ADD COLUMN IF NOT EXISTS labels_assigned_to BIGINT REFERENCES app_user(user_id),
    ADD COLUMN IF NOT EXISTS transcript_reviewed_by BIGINT REFERENCES app_user(user_id),
    ADD COLUMN IF NOT EXISTS transcript_reviewed_at TIMESTAMPTZ,
    ADD COLUMN IF NOT EXISTS labels_reviewed_by BIGINT REFERENCES app_user(user_id),
    ADD COLUMN IF NOT EXISTS labels_reviewed_at TIMESTAMPTZ;

ALTER TABLE source_video
    DROP CONSTRAINT IF EXISTS ck_source_video_claim;
ALTER TABLE source_video
    ADD CONSTRAINT ck_source_video_claim CHECK (
        status NOT IN ('transcript_in_review', 'label_in_review')
        OR (claimed_by IS NOT NULL AND claim_expires_at IS NOT NULL));

ALTER TABLE user_consent
    ADD COLUMN IF NOT EXISTS signature_key VARCHAR(1024),
    ADD COLUMN IF NOT EXISTS profile_snapshot JSONB;

CREATE TABLE IF NOT EXISTS user_consent_signature (
    signature_id    BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    user_id         BIGINT NOT NULL REFERENCES user_consent(user_id) ON DELETE RESTRICT,
    version         VARCHAR(32) NOT NULL REFERENCES consent_document(version) ON DELETE RESTRICT,
    accepted_at     TIMESTAMPTZ NOT NULL,
    signature_key   VARCHAR(1024) NOT NULL,
    profile_snapshot JSONB NOT NULL,
    CONSTRAINT ck_user_consent_signature_snapshot
        CHECK (jsonb_typeof(profile_snapshot) = 'object')
);

CREATE INDEX IF NOT EXISTS idx_user_consent_signature_user_version
    ON user_consent_signature (user_id, version, accepted_at DESC);

INSERT INTO system_config (config_key, config_value, value_type, description)
VALUES ('system.contact_email', '', 'string', 'Contact email included in signed consent PDFs')
ON CONFLICT (config_key) DO NOTHING;

COMMIT;
