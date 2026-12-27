CREATE TABLE llm_key_daily_usage (
    key_hash text NOT NULL,
    usage_day date NOT NULL,
    requests bigint NOT NULL,
    tokens bigint NOT NULL,
    missing_tokens bigint NOT NULL,
    PRIMARY KEY (key_hash, usage_day)
);
COMMENT ON TABLE background_job IS 'CodeSwitchLabel baseline V86';
