-- Only repair the old two-recordings-per-sentence pattern on open linked tasks.
WITH repaired AS (
    UPDATE task AS review
    SET target_qty = source.target_qty
    FROM task AS source
    WHERE review.recording_task_id = source.task_id
      AND source.task_type = 'recording'
      AND review.task_type = 'review'
      AND review.status = 'in_progress'
      AND review.target_qty = 2 * source.target_qty::bigint
    RETURNING review.task_id, review.target_qty
)
UPDATE task_assignment AS assignment
SET target_qty = repaired.target_qty
FROM repaired
WHERE assignment.task_id = repaired.task_id
  AND assignment.assignment_status IN ('active', 'completed')
  AND assignment.target_qty = 2 * repaired.target_qty::bigint;
