ALTER TABLE import_batch
    ADD COLUMN IF NOT EXISTS merged_into_batch_id BIGINT REFERENCES import_batch(batch_id) ON DELETE SET NULL;

ALTER TABLE task
    ADD COLUMN IF NOT EXISTS assigned_manager_id BIGINT REFERENCES app_user(user_id) ON DELETE SET NULL,
    ADD COLUMN IF NOT EXISTS import_batch_id BIGINT REFERENCES import_batch(batch_id) ON DELETE SET NULL;

CREATE INDEX IF NOT EXISTS idx_task_assigned_manager
    ON task (assigned_manager_id) WHERE assigned_manager_id IS NOT NULL;

CREATE OR REPLACE FUNCTION fn_require_task_manager_creator() RETURNS trigger AS $$
DECLARE
    v_role_name VARCHAR(32);
BEGIN
    SELECT r.role_name
      INTO v_role_name
      FROM app_user u
      JOIN role r ON r.role_id = u.role_id
     WHERE u.user_id = NEW.created_by;

    IF TG_TABLE_NAME = 'wave' THEN
        IF v_role_name IS DISTINCT FROM 'admin'
           AND v_role_name IS DISTINCT FROM 'task_manager' THEN
            RAISE EXCEPTION 'wave creator (user %) must have admin or task_manager role', NEW.created_by;
        END IF;
    ELSIF TG_TABLE_NAME = 'task' THEN
        IF v_role_name IS DISTINCT FROM 'admin'
           AND v_role_name IS DISTINCT FROM 'task_manager' THEN
            RAISE EXCEPTION 'task creator (user %) must have admin or task_manager role', NEW.created_by;
        END IF;
    END IF;

    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE OR REPLACE FUNCTION fn_validate_task_assignment_role() RETURNS trigger AS $$
DECLARE
    v_task_type task_type;
    v_role_name VARCHAR(32);
    v_status    user_status;
BEGIN
    SELECT task_type INTO v_task_type FROM task WHERE task_id = NEW.task_id;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'task % does not exist', NEW.task_id;
    END IF;

    SELECT r.role_name, u.status INTO v_role_name, v_status
      FROM app_user u
      JOIN role r ON r.role_id = u.role_id
     WHERE u.user_id = NEW.user_id;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'user % does not exist', NEW.user_id;
    END IF;

    IF v_status <> 'active' THEN
        RAISE EXCEPTION 'user % is not active (status: %)', NEW.user_id, v_status;
    END IF;

    IF v_task_type IN ('recording', 'contribution') AND v_role_name NOT IN ('speaker', 'reviewer') THEN
        RAISE EXCEPTION 'recording/contribution task % can only be assigned to a speaker or reviewer (user % has role %)',
            NEW.task_id, NEW.user_id, v_role_name;
    ELSIF v_task_type = 'review' AND v_role_name <> 'reviewer' THEN
        RAISE EXCEPTION 'review task % can only be assigned to a reviewer (user % has role %)',
            NEW.task_id, NEW.user_id, v_role_name;
    END IF;

    RETURN NEW;
END;
$$ LANGUAGE plpgsql;
