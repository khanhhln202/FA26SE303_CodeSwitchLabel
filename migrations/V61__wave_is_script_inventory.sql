-- Wave is an inventory for imported scripts. Recording tasks prefer scripts from
-- their Wave, then use available scripts outside every Wave when the inventory is short.
CREATE OR REPLACE FUNCTION fn_backfill_recording_task_from_wave(p_task_id BIGINT, p_count INT)
RETURNS INT LANGUAGE plpgsql AS $$
DECLARE v_added INT := 0; v_wave BIGINT; v_domain TEXT;
BEGIN
  SELECT t.wave_id, t.domain
    INTO v_wave, v_domain
    FROM task t
   WHERE t.task_id = p_task_id AND t.task_type = 'recording';
  IF NOT FOUND OR v_wave IS NULL OR p_count <= 0 THEN RETURN 0; END IF;

  INSERT INTO task_script (task_id, script_id, status, included_at, assignee_user_id)
  SELECT p_task_id, s.script_id, 'pending', now(), NULL
  FROM script s
  WHERE s.status = 'validated' AND s.domain = v_domain
    AND (s.wave_id = v_wave OR s.wave_id IS NULL)
    AND NOT EXISTS (
      SELECT 1 FROM task_script ts
      JOIN task t2 ON t2.task_id = ts.task_id
      WHERE ts.script_id = s.script_id
        AND t2.task_type = 'recording'
        AND t2.status <> 'cancelled'
        AND ts.status IN ('pending', 'buffer', 'reported')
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
    AND NOT EXISTS (
      SELECT 1 FROM free_batch_script fbs WHERE fbs.script_id = s.script_id
    )
  ORDER BY CASE WHEN s.wave_id = v_wave THEN 0 ELSE 1 END, s.created_at, s.script_id
  LIMIT p_count
  FOR UPDATE OF s SKIP LOCKED
  ON CONFLICT (task_id, script_id) WHERE assignee_user_id IS NULL DO NOTHING;

  GET DIAGNOSTICS v_added = ROW_COUNT;
  RETURN v_added;
END $$;
