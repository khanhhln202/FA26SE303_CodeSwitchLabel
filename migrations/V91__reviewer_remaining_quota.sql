-- A panel member may have no unstarted pairs left, but can still break ties.
ALTER TABLE task_assignment
    DROP CONSTRAINT ck_task_assignment_target_qty,
    ADD CONSTRAINT ck_task_assignment_target_qty CHECK (target_qty IS NULL OR target_qty >= 0);
