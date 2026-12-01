BEGIN;

CREATE OR REPLACE FUNCTION fn_validate_task_creator_assigned() RETURNS trigger AS $$
DECLARE
    v_assigned_to BIGINT;
    v_creator_role VARCHAR(32);
BEGIN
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

COMMIT;
