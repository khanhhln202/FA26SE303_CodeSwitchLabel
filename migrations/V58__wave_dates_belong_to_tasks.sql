BEGIN;

DROP TRIGGER IF EXISTS trg_task_wave_window ON task;
DROP FUNCTION IF EXISTS fn_validate_task_wave_window();

DROP TRIGGER IF EXISTS trg_wave_target_update ON wave;
CREATE OR REPLACE FUNCTION fn_validate_wave_target_update() RETURNS trigger AS $$
DECLARE
    v_task_total BIGINT;
BEGIN
    IF NEW.target_qty IS DISTINCT FROM OLD.target_qty THEN
        SELECT COALESCE(SUM(target_qty), 0)
          INTO v_task_total
          FROM task
         WHERE wave_id = NEW.wave_id;

        IF v_task_total > NEW.target_qty THEN
            RAISE EXCEPTION
                'wave % target % is below allocated task quantity %',
                NEW.wave_id, NEW.target_qty, v_task_total;
        END IF;
    END IF;

    RETURN NEW;
END $$ LANGUAGE plpgsql;

CREATE TRIGGER trg_wave_target_update
    BEFORE UPDATE OF target_qty ON wave
    FOR EACH ROW EXECUTE FUNCTION fn_validate_wave_target_update();

DROP VIEW v_wave_progress;
DROP INDEX IF EXISTS idx_wave_dates;
ALTER TABLE wave DROP CONSTRAINT IF EXISTS ck_wave_dates;

UPDATE task t
   SET start_date = COALESCE(t.start_date, w.start_date),
       deadline = COALESCE(
           t.deadline,
           ((w.end_date + 1)::timestamp AT TIME ZONE 'Asia/Ho_Chi_Minh') - INTERVAL '1 microsecond'
       )
  FROM wave w
 WHERE t.wave_id = w.wave_id;

ALTER TABLE wave DROP COLUMN start_date, DROP COLUMN end_date;

CREATE VIEW v_wave_progress AS
SELECT
    c.wave_id,
    c.wave_name,
    c.domain,
    c.target_qty AS wave_target_qty,
    c.status AS wave_status,
    c.assigned_to,
    GREATEST(
        COALESCE(SUM(t.target_qty) FILTER (WHERE t.task_type = 'recording'), 0),
        COALESCE(SUM(t.target_qty) FILTER (WHERE t.task_type = 'contribution'), 0)
    ) AS allocated_task_qty,
    c.target_qty - GREATEST(
        COALESCE(SUM(t.target_qty) FILTER (WHERE t.task_type = 'recording'), 0),
        COALESCE(SUM(t.target_qty) FILTER (WHERE t.task_type = 'contribution'), 0)
    ) AS remaining_task_qty,
    COUNT(t.task_id) AS task_count,
    COUNT(t.task_id) FILTER (WHERE t.status = 'completed') AS completed_task_count
FROM wave c
LEFT JOIN task t ON t.wave_id = c.wave_id
GROUP BY c.wave_id, c.wave_name, c.domain, c.target_qty, c.status, c.assigned_to;

COMMIT;
