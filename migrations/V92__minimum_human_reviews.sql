-- Restore the standard tie-break configuration for legacy single-vote installations.
UPDATE system_config SET config_value = '3'
 WHERE config_key = 'review.rounds_required' AND config_value::integer < 2;

ALTER TABLE system_config ADD CONSTRAINT ck_review_rounds_minimum CHECK (
        CASE WHEN config_key = 'review.rounds_required' THEN config_value::integer >= 2 ELSE TRUE END);

CREATE OR REPLACE FUNCTION fn_review_majority_status() RETURNS trigger AS $$ DECLARE
    v_rounds_required INT;
    v_majority        INT;
    v_ai_id           BIGINT;
    v_total           INT;
    v_approved        INT;
    v_rejected        INT;
    v_final           recording_status;
BEGIN
    SELECT COALESCE(NULLIF(config_value, '')::int, 3)
      INTO v_rounds_required
      FROM system_config
     WHERE config_key = 'review.rounds_required';

    IF v_rounds_required IS NULL OR v_rounds_required < 2 THEN
        v_rounds_required := 3;
    END IF;

    SELECT user_id INTO v_ai_id FROM app_user WHERE email = 'ai-reviewer@codeswitchlabel.local';
    IF NEW.reviewer_id = v_ai_id AND (v_rounds_required <> 3 OR NOT (
        SELECT count(*) = 2 AND count(*) FILTER (WHERE decision = 'approved') = 1
          FROM review WHERE recording_id = NEW.recording_id AND reviewer_id <> v_ai_id
    )) THEN
        RAISE EXCEPTION 'AI requires two opposing human votes' USING ERRCODE = '23514';
    END IF;

    v_majority := (v_rounds_required / 2) + 1;

    SELECT COUNT(*), COUNT(*) FILTER (WHERE decision = 'approved')
      INTO v_total, v_approved
      FROM review WHERE recording_id = NEW.recording_id;

    v_rejected := v_total - v_approved;

    -- Chốt NGAY khi một bên đã quá bán: những lượt còn lại không lật được kết quả nữa,
    -- nên bắt người đọc chờ thêm chỉ làm chậm việc thu lại.
    IF v_approved >= v_majority THEN
        v_final := 'approved';
    ELSIF v_rejected >= v_majority THEN
        v_final := 'rejected';
    ELSIF v_total >= v_rounds_required THEN
        -- Chỉ xảy ra khi số vòng là số CHẴN và hai bên hoà (2-2 khi cần 4 lượt):
        -- không đủ phiếu đạt thì trượt, đúng như nhánh cũ.
        v_final := 'rejected';
    ELSE
        RETURN NEW;
    END IF;

    UPDATE recording SET status = v_final
     WHERE recording_id = NEW.recording_id AND status = 'pending_review';

    -- V18: KHÔNG đẩy câu về duyệt nội dung nữa. Xem ghi chú ở đầu migration V18.
    RETURN NEW;
END $$ LANGUAGE plpgsql;
