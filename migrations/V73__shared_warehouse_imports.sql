ALTER TABLE script_import_job ADD COLUMN IF NOT EXISTS initial_wave_version TEXT;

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

CREATE OR REPLACE FUNCTION fn_script_validated_by_domain_reviewer() RETURNS trigger AS $$ BEGIN
    IF NEW.status = 'validated'
       AND (TG_OP = 'INSERT' OR OLD.status IS DISTINCT FROM 'validated') THEN
        IF NOT EXISTS (
            SELECT 1
              FROM script_review sr
              JOIN app_user u ON u.user_id = sr.user_id
              JOIN role r ON r.role_id = u.role_id
             WHERE sr.script_id = NEW.script_id
               AND sr.action IN ('accepted','edited')
               AND (TG_OP = 'INSERT' OR sr.reviewed_at >= OLD.updated_at)
               AND (r.role_name = 'admin'
                    OR (r.role_name = 'task_manager' AND sr.action = 'accepted'
                        AND NEW.created_by = sr.user_id AND NEW.contribution_task_id IS NULL
                        AND EXISTS (SELECT 1 FROM import_batch b
                                     WHERE b.batch_id = NEW.import_batch_id AND b.imported_by = sr.user_id))
                    OR EXISTS (
                        SELECT 1 FROM user_domain ud
                         WHERE ud.user_id = sr.user_id
                           AND ud.domain = NEW.domain))
        ) THEN
            RAISE EXCEPTION
                'script % cannot be validated: no accepted/edited review by a reviewer qualified for domain % after last reset',
                NEW.script_id, NEW.domain;
        END IF;
    END IF;
    RETURN NEW;
END $$ LANGUAGE plpgsql;

-- Repair only missing counts supported by existing links. Never move or approve historical scripts.
UPDATE import_batch b SET script_count = counts.qty
FROM (SELECT import_batch_id, count(*)::int AS qty FROM script
      WHERE import_batch_id IS NOT NULL GROUP BY import_batch_id) counts
WHERE b.batch_id = counts.import_batch_id AND b.script_count = 0;

UPDATE wave w SET imported_qty = counts.qty
FROM (SELECT wave_id, count(*)::int AS qty FROM script
      WHERE wave_id IS NOT NULL AND import_batch_id IS NOT NULL GROUP BY wave_id) counts
WHERE w.wave_id = counts.wave_id AND w.imported_qty = 0;
