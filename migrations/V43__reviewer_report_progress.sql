CREATE OR REPLACE VIEW v_reviewer_performance AS
SELECT
    u.user_id,
    u.full_name,
    COUNT(rv.review_id)                              AS reviews_done,
    COUNT(*) FILTER (WHERE rv.decision = 'approved') AS approvals,
    COUNT(*) FILTER (WHERE rv.decision = 'rejected') AS rejections,
    (SELECT COUNT(*) FROM script_proposal p
      WHERE p.kind = 'report' AND p.decided_by = u.user_id) AS reports_processed
FROM app_user u
LEFT JOIN review rv ON rv.reviewer_id = u.user_id
WHERE u.role_id = (SELECT role_id FROM role WHERE role_name = 'reviewer')
  AND (rv.review_id IS NOT NULL OR EXISTS (
      SELECT 1 FROM script_proposal p
       WHERE p.kind = 'report' AND p.decided_by = u.user_id))
GROUP BY u.user_id, u.full_name;
