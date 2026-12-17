CREATE TABLE IF NOT EXISTS llm_config_state (
    singleton boolean PRIMARY KEY DEFAULT true CHECK (singleton),
    version bigint NOT NULL DEFAULT 0,
    activated_at timestamptz,
    updated_by bigint
);
INSERT INTO llm_config_state DEFAULT VALUES ON CONFLICT DO NOTHING;

CREATE TABLE IF NOT EXISTS llm_configs (
    id uuid PRIMARY KEY,
    name varchar(128) NOT NULL,
    provider varchar(64) NOT NULL,
    endpoint text NOT NULL,
    model varchar(256) NOT NULL,
    api_key_encrypted text,
    stage varchar(16) NOT NULL CHECK (stage IN ('initial','crossCheck')),
    priority integer NOT NULL CHECK (priority > 0),
    timeout_seconds integer NOT NULL CHECK (timeout_seconds BETWEEN 1 AND 600),
    is_enabled boolean NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    updated_by bigint NOT NULL,
    UNIQUE (stage, priority) DEFERRABLE INITIALLY DEFERRED
);
