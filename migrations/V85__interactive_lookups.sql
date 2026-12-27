-- Match the expression used for case-insensitive login without changing legacy uniqueness rules.
CREATE INDEX app_user_email_lookup ON app_user (lower(email));
ANALYZE app_user;
-- The active-only uniqueness index cannot cover history or NOT IN status predicates.
CREATE INDEX task_assignment_lookup ON task_assignment (task_id, assignment_status)
    INCLUDE (user_id, target_qty);
ANALYZE task_assignment;
COMMENT ON TABLE background_job IS 'CodeSwitchLabel baseline V85';
