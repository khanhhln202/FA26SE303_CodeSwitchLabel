-- Keep the .NET ordinal comparison semantics, including untagged legacy scripts.
-- NULL marks a key that must be computed before accepting a negative result.
CREATE TABLE script_lookup (
    script_id varchar(16) PRIMARY KEY REFERENCES script(script_id) ON DELETE CASCADE ON UPDATE CASCADE,
    comparison_key text COLLATE "C"
);
INSERT INTO script_lookup(script_id) SELECT script_id FROM script;
CREATE INDEX script_lookup_value ON script_lookup USING hash(comparison_key);
CREATE INDEX script_lookup_pending ON script_lookup(script_id) WHERE comparison_key IS NULL;

CREATE FUNCTION invalidate_script_lookup() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'INSERT' OR NEW.cs_content IS DISTINCT FROM OLD.cs_content THEN
        INSERT INTO script_lookup(script_id) VALUES (NEW.script_id)
        ON CONFLICT (script_id) DO UPDATE SET comparison_key = NULL;
    END IF;
    RETURN NEW;
END $$;
CREATE TRIGGER script_lookup_changed AFTER INSERT OR UPDATE OF cs_content ON script
    FOR EACH ROW EXECUTE FUNCTION invalidate_script_lookup();
ANALYZE script_lookup;

-- The pool allocator locks the first eligible scripts in this order.
CREATE INDEX script_domain_available ON script(domain,created_at,script_id)
    WHERE status='validated' AND wave_id IS NULL AND contribution_task_id IS NULL;
COMMENT ON TABLE background_job IS 'CodeSwitchLabel baseline V84';
