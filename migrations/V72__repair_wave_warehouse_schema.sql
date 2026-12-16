-- Restore V71 even when schema_migration already lists it but the database is older.
ALTER TABLE wave ADD COLUMN IF NOT EXISTS merged_into_wave_id BIGINT;
ALTER TABLE task ADD COLUMN IF NOT EXISTS warehouse_wave_only BOOLEAN NOT NULL DEFAULT FALSE;

CREATE OR REPLACE FUNCTION fn_validate_task_creator_assigned() RETURNS trigger AS $$
DECLARE
    v_assigned_to BIGINT;
    v_creator_role VARCHAR(32);
    v_actor_role VARCHAR(32);
BEGIN
    IF TG_OP = 'UPDATE' AND NEW.wave_id IS DISTINCT FROM OLD.wave_id THEN
        SELECT r.role_name
          INTO v_actor_role
          FROM app_user u
          JOIN role r ON r.role_id = u.role_id
         WHERE u.user_id = NULLIF(current_setting('app.user_id', true), '')::BIGINT;

        IF v_actor_role = 'admin' OR (v_actor_role = 'task_manager' AND EXISTS (
            SELECT 1 FROM wave src JOIN wave dst ON dst.wave_id = NEW.wave_id
            WHERE src.wave_id = OLD.wave_id
              AND src.assigned_to = NULLIF(current_setting('app.user_id', true), '')::BIGINT
              AND dst.assigned_to = src.assigned_to
        )) THEN
            RETURN NEW;
        END IF;
    END IF;

    -- Standalone task: no wave assignment rule applies.
    IF NEW.wave_id IS NULL THEN
        RETURN NEW;
    END IF;

    SELECT c.assigned_to
      INTO v_assigned_to
      FROM wave c
     WHERE c.wave_id = NEW.wave_id;

    IF NOT FOUND THEN
        RAISE EXCEPTION 'wave % does not exist', NEW.wave_id;
    END IF;

    IF v_assigned_to IS NULL THEN
        RAISE EXCEPTION
            'wave % has no assigned task manager yet; assign it before creating tasks',
            NEW.wave_id;
    END IF;

    IF v_assigned_to IS DISTINCT FROM NEW.created_by THEN
        SELECT r.role_name
          INTO v_creator_role
          FROM app_user u
          JOIN role r ON r.role_id = u.role_id
         WHERE u.user_id = NEW.created_by;

        IF v_creator_role IS DISTINCT FROM 'admin' THEN
            RAISE EXCEPTION
                'task creator (user %) must be the assigned task manager (user %) or an admin of wave %',
                NEW.created_by, v_assigned_to, NEW.wave_id;
        END IF;
    END IF;

    RETURN NEW;
END $$ LANGUAGE plpgsql;

CREATE OR REPLACE FUNCTION fn_backfill_recording_task_from_wave(p_task_id BIGINT, p_count INT)
RETURNS INT LANGUAGE plpgsql AS $$
DECLARE v_added INT := 0; v_wave BIGINT; v_domain TEXT; v_wave_only BOOLEAN;
BEGIN
  SELECT t.wave_id, t.domain, t.warehouse_wave_only
    INTO v_wave, v_domain, v_wave_only
    FROM task t
   WHERE t.task_id = p_task_id AND t.task_type = 'recording';
  IF NOT FOUND OR v_wave IS NULL OR p_count <= 0 THEN RETURN 0; END IF;

  INSERT INTO task_script (task_id, script_id, status, included_at, assignee_user_id)
  SELECT p_task_id, s.script_id, 'pending', now(), NULL
  FROM script s
  WHERE s.status = 'validated' AND s.domain = v_domain
    AND (s.wave_id = v_wave OR (NOT v_wave_only AND s.wave_id IS NULL AND s.contribution_task_id IS NULL))
    AND NOT EXISTS (
      SELECT 1 FROM task_script ts
      JOIN task t2 ON t2.task_id = ts.task_id
      WHERE ts.script_id = s.script_id
        AND t2.task_type = 'recording'
        AND t2.status <> 'cancelled'
        AND (ts.status IN ('pending', 'buffer', 'reported') OR (v_wave_only AND ts.status = 'skipped'))
    )
    AND NOT EXISTS (
      SELECT 1 FROM task_script ts
      WHERE ts.task_id = p_task_id AND ts.script_id = s.script_id
    )
    AND NOT EXISTS (
      SELECT 1 FROM script_proposal p
      WHERE p.script_id = s.script_id AND p.status = 'pending'
    )
    AND NOT EXISTS (
      SELECT 1 FROM recording r
      WHERE r.script_id = s.script_id
        AND r.status IN ('pending_review', 'approved')
    )
  ORDER BY CASE WHEN s.wave_id = v_wave THEN 0 ELSE 1 END, s.created_at, s.script_id
  LIMIT p_count
  FOR UPDATE OF s SKIP LOCKED
  ON CONFLICT (task_id, script_id) WHERE assignee_user_id IS NULL DO NOTHING;

  GET DIAGNOSTICS v_added = ROW_COUNT;
  RETURN v_added;
END $$;
