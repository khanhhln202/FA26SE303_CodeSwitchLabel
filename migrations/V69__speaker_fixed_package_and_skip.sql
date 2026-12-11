-- V69: gói câu cố định cho Speaker, bỏ hàng đợi ghi âm, thêm trạng thái 'skipped'.
--
-- Câu thuộc đúng gói của Speaker trong task_script (assignee_user_id). Hàng đợi
-- script_queue chỉ còn phục vụ duyệt văn bản; nhánh stage = 'recording' là dead code.

ALTER TYPE task_script_status ADD VALUE IF NOT EXISTS 'skipped';

BEGIN;

-- 1. Bỏ toàn bộ hàng đợi ghi âm cũ. Không ai đọc nữa sau khi service chuyển sang task_script.
DELETE FROM script_queue WHERE stage = 'recording';

-- 2. validated chỉ còn đóng chặng duyệt văn bản, không mở chặng ghi âm.
CREATE OR REPLACE FUNCTION fn_script_queue_sync() RETURNS trigger AS $$ BEGIN
    IF NEW.status = 'pending_validation' THEN
        INSERT INTO script_queue (script_id, stage, state)
        VALUES (NEW.script_id, 'text_review', 'queued')
        ON CONFLICT (script_id, stage) WHERE state IN ('queued','claimed')
        DO NOTHING;

    ELSIF NEW.status = 'validated' THEN
        UPDATE script_queue
           SET state = 'dropped'
         WHERE script_id = NEW.script_id AND stage = 'text_review' AND state IN ('queued','claimed');

    ELSIF NEW.status IN ('rejected', 'deactivated') THEN
        UPDATE script_queue
           SET state = 'dropped'
         WHERE script_id = NEW.script_id AND state IN ('queued','claimed');
    END IF;

    RETURN NEW;
END $$ LANGUAGE plpgsql;

-- 3. Đề xuất không còn điều khiển hàng đợi ghi âm nữa — bỏ trigger và hàm chết.
DROP TRIGGER IF EXISTS trg_script_proposal_sync ON script_proposal;
DROP FUNCTION IF EXISTS fn_script_proposal_sync();

-- 4. Báo lỗi (report) được gửi cả khi câu đã có bản ghi: nó không đổi nội dung câu.
--    Đề xuất sửa nội dung vẫn bị chặn vì sẽ làm transcript lệch âm thanh.
CREATE OR REPLACE FUNCTION fn_script_proposal_guard() RETURNS trigger AS $$
DECLARE
    v_status script_status;
BEGIN
    SELECT status INTO v_status FROM script WHERE script_id = NEW.script_id;

    IF v_status IS DISTINCT FROM 'validated' THEN
        RAISE EXCEPTION 'proposal: script % must be validated (currently %)', NEW.script_id, v_status;
    END IF;

    IF NEW.kind <> 'report'
       AND EXISTS (SELECT 1 FROM recording WHERE script_id = NEW.script_id) THEN
        RAISE EXCEPTION 'proposal: script % already has recordings', NEW.script_id;
    END IF;

    RETURN NEW;
END $$ LANGUAGE plpgsql;

-- 5. Backfill dữ liệu cũ: mục chưa gán của task recording đang mở được chia vòng tròn
--    cho người nhận task. Bỏ qua cặp mà Speaker đó đã có dòng trong cùng task.
WITH open_tasks AS (
    SELECT t.task_id
      FROM task t
     WHERE t.task_type = 'recording'
       AND t.status <> 'cancelled'
),
speakers AS (
    SELECT a.task_id,
           a.user_id,
           row_number() OVER (PARTITION BY a.task_id ORDER BY a.assigned_at, a.user_id) - 1 AS rn,
           count(*) OVER (PARTITION BY a.task_id) AS total
      FROM task_assignment a
      JOIN open_tasks ot ON ot.task_id = a.task_id
      JOIN app_user u ON u.user_id = a.user_id
      JOIN role r ON r.role_id = u.role_id
     WHERE a.assignment_status IN ('active', 'completed')
       AND r.role_name = 'speaker'
),
items AS (
    SELECT ts.task_script_id,
           ts.task_id,
           ts.script_id,
           row_number() OVER (PARTITION BY ts.task_id
                              ORDER BY ts.included_at, ts.task_script_id) - 1 AS rn
      FROM task_script ts
      JOIN open_tasks ot ON ot.task_id = ts.task_id
     WHERE ts.status = 'pending'
       AND ts.assignee_user_id IS NULL
)
UPDATE task_script ts
   SET assignee_user_id = sp.user_id
  FROM items i
  JOIN speakers sp
    ON sp.task_id = i.task_id
   AND sp.rn = i.rn % sp.total
 WHERE ts.task_script_id = i.task_script_id
   AND NOT EXISTS (
       SELECT 1
         FROM task_script x
        WHERE x.task_id = i.task_id
          AND x.script_id = i.script_id
          AND x.assignee_user_id = sp.user_id
   );

COMMIT;
