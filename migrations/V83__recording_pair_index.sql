-- Derived only. The original recordings, decisions and release snapshots remain authoritative.
CREATE VIEW recording_pair_source AS
SELECT speaker_id, script_id, max(recorded_at) AS last_at, sum(duration_sec) AS duration,
       max(recording_id) FILTER (WHERE sentence_variant = 'code_switching') AS cs_id,
       max(recording_id) FILTER (WHERE sentence_variant = 'pure_vietnamese') AS vi_id,
       max(status::text) FILTER (WHERE sentence_variant = 'code_switching') AS cs_status,
       max(status::text) FILTER (WHERE sentence_variant = 'pure_vietnamese') AS vi_status
FROM (
    SELECT DISTINCT ON (speaker_id, script_id, sentence_variant)
           speaker_id, script_id, sentence_variant, recorded_at, recording_id, status, duration_sec
    FROM recording
    ORDER BY speaker_id, script_id, sentence_variant, recorded_at DESC, recording_id DESC
) latest GROUP BY speaker_id, script_id;

CREATE TABLE recording_pair_index AS SELECT * FROM recording_pair_source;
ALTER TABLE recording_pair_index
    ADD PRIMARY KEY (speaker_id, script_id),
    ALTER COLUMN last_at SET NOT NULL,
    ALTER COLUMN duration SET NOT NULL,
    ADD CHECK (cs_id IS NOT NULL OR vi_id IS NOT NULL);
CREATE INDEX recording_pair_recent ON recording_pair_index(last_at DESC, script_id, speaker_id);
CREATE INDEX recording_pair_script ON recording_pair_index(script_id, speaker_id);
ANALYZE recording_pair_index;

CREATE FUNCTION refresh_recording_pair(who bigint, item varchar) RETURNS void
LANGUAGE plpgsql AS $$
BEGIN
    -- Serialize changes to different variants of the same pair, including the first insert.
    PERFORM pg_advisory_xact_lock(431511, hashtext(who::text || '/' || item));
    INSERT INTO recording_pair_index
    SELECT * FROM recording_pair_source WHERE speaker_id = who AND script_id = item
    ON CONFLICT (speaker_id,script_id) DO UPDATE SET
        last_at = excluded.last_at, duration = excluded.duration,
        cs_id = excluded.cs_id, vi_id = excluded.vi_id,
        cs_status = excluded.cs_status, vi_status = excluded.vi_status;
    IF NOT FOUND THEN
        DELETE FROM recording_pair_index WHERE speaker_id = who AND script_id = item;
    END IF;
END $$;

CREATE FUNCTION sync_recording_pair() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'TRUNCATE' THEN
        TRUNCATE recording_pair_index;
        RETURN NULL;
    END IF;
    IF TG_OP = 'DELETE' OR (TG_OP = 'UPDATE' AND
        (OLD.speaker_id,OLD.script_id) IS DISTINCT FROM (NEW.speaker_id,NEW.script_id)) THEN
        PERFORM refresh_recording_pair(OLD.speaker_id,OLD.script_id);
    END IF;
    IF TG_OP <> 'DELETE' THEN
        PERFORM refresh_recording_pair(NEW.speaker_id,NEW.script_id);
    END IF;
    RETURN NULL;
END $$;

CREATE TRIGGER recording_pair_changes AFTER INSERT OR DELETE OR UPDATE OF
    recording_id, speaker_id, script_id, sentence_variant, status, duration_sec, recorded_at
ON recording FOR EACH ROW EXECUTE FUNCTION sync_recording_pair();
CREATE TRIGGER recording_pair_reset AFTER TRUNCATE ON recording
FOR EACH STATEMENT EXECUTE FUNCTION sync_recording_pair();

-- Resolve legacy pending takes using the current review threshold at read time.
CREATE FUNCTION effective_take_status(take_id varchar, stored text, rounds integer)
RETURNS text LANGUAGE sql STABLE STRICT PARALLEL SAFE COST 5 AS $$
    SELECT CASE WHEN stored <> 'pending_review' THEN stored ELSE (
        SELECT CASE WHEN count(*) FILTER (WHERE decision='approved') > rounds / 2 THEN 'approved'
                    WHEN count(*) FILTER (WHERE decision='rejected') > rounds / 2 OR count(*) >= rounds THEN 'rejected'
                    ELSE 'pending_review' END FROM review WHERE recording_id = take_id
    ) END
$$;
COMMENT ON TABLE background_job IS 'CodeSwitchLabel baseline V83';
