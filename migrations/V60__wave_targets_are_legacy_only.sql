-- Wave targets are retained as legacy response fields, but task targets are independent.
BEGIN;

ALTER TABLE wave DROP CONSTRAINT IF EXISTS ck_wave_target_qty;
ALTER TABLE wave ALTER COLUMN target_qty SET DEFAULT 0;

DROP TRIGGER IF EXISTS trg_task_wave_target ON task;
DROP FUNCTION IF EXISTS fn_validate_wave_task_target();

DROP TRIGGER IF EXISTS trg_wave_target_update ON wave;
DROP FUNCTION IF EXISTS fn_validate_wave_target_update();

CREATE OR REPLACE FUNCTION fn_backfill_recording_task_from_wave(p_task_id BIGINT, p_count INT)
RETURNS INT LANGUAGE plpgsql AS $$
DECLARE v_added INT := 0; v_wave BIGINT; v_domain TEXT;
BEGIN
  SELECT t.wave_id, t.domain
    INTO v_wave, v_domain
    FROM task t
   WHERE t.task_id = p_task_id AND t.task_type = 'recording';
  IF v_wave IS NULL THEN RETURN 0; END IF;

  INSERT INTO task_script (task_id, script_id, status, included_at, assignee_user_id)
  SELECT p_task_id, s.script_id, 'pending', now(), NULL
  FROM script s
  WHERE s.status = 'validated' AND s.domain = v_domain AND s.wave_id = v_wave
    AND NOT EXISTS (
      SELECT 1 FROM task_script ts
      JOIN task t2 ON t2.task_id = ts.task_id
      WHERE ts.script_id = s.script_id
        AND t2.wave_id = v_wave
        AND t2.task_type = 'recording'
    )
  ORDER BY s.created_at, s.script_id
  LIMIT p_count
  ON CONFLICT (task_id, script_id) WHERE assignee_user_id IS NULL DO NOTHING;

  GET DIAGNOSTICS v_added = ROW_COUNT;
  RETURN v_added;
END $$;

DROP VIEW v_wave_progress;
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
    0::BIGINT AS remaining_task_qty,
    COUNT(t.task_id) AS task_count,
    COUNT(t.task_id) FILTER (WHERE t.status = 'completed') AS completed_task_count
FROM wave c
LEFT JOIN task t ON t.wave_id = c.wave_id
GROUP BY c.wave_id, c.wave_name, c.domain, c.target_qty, c.status, c.assigned_to;

COMMIT;
