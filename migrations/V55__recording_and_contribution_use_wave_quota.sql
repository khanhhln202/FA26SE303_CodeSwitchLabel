-- A wave's sentence-pair target includes speaker Recording and Contribution work.
-- The corresponding Review tasks process those same items and do not consume quota.
BEGIN;

DO $$
DECLARE
    definition TEXT;
BEGIN
    SELECT pg_get_functiondef('fn_validate_wave_task_target()'::regprocedure)
      INTO definition;

    definition := replace(
        definition,
        'IF NEW.task_type <> ''recording'' THEN',
        'IF NEW.task_type NOT IN (''recording'', ''contribution'') THEN');
    definition := replace(
        definition,
        't.task_type = ''recording''',
        't.task_type IN (''recording'', ''contribution'')');

    IF position('IF NEW.task_type NOT IN (''recording'', ''contribution'') THEN' IN definition) = 0
       OR position('t.task_type IN (''recording'', ''contribution'')' IN definition) = 0 THEN
        RAISE EXCEPTION 'Could not update fn_validate_wave_task_target for speaker task quota';
    END IF;

    EXECUTE definition;
END $$;

CREATE OR REPLACE VIEW v_wave_progress AS
SELECT
    c.wave_id,
    c.wave_name,
    c.domain,
    c.target_qty AS wave_target_qty,
    c.start_date,
    c.end_date,
    c.status AS wave_status,
    c.assigned_to,
    COALESCE(SUM(t.target_qty) FILTER (WHERE t.task_type IN ('recording', 'contribution')), 0) AS allocated_task_qty,
    c.target_qty - COALESCE(SUM(t.target_qty) FILTER (WHERE t.task_type IN ('recording', 'contribution')), 0) AS remaining_task_qty,
    COUNT(t.task_id) AS task_count,
    COUNT(t.task_id) FILTER (WHERE t.status = 'completed') AS completed_task_count
FROM wave c
LEFT JOIN task t ON t.wave_id = c.wave_id
GROUP BY
    c.wave_id,
    c.wave_name,
    c.domain,
    c.target_qty,
    c.start_date,
    c.end_date,
    c.status,
    c.assigned_to;

COMMIT;
