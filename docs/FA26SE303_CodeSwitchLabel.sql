-- ============================================================
-- CodeSwitchLabel — Speech Data Collection & QC System
-- PostgreSQL schema (v11+, 13+ recommended)
-- Run: psql -d codeswitchlabel -f FA26SE303_CodeSwitchLabel.sql
--
-- Lược đồ hợp nhất: file này đã gộp mọi migration trong migrations/ tới mốc ở
-- dòng BASELINE bên dưới. deploy/deploy.sh đọc đúng dòng đó để ghi sổ
-- schema_migration khi database vừa sinh ra từ file này, nhờ vậy lần deploy đầu
-- không áp lại những migration đã nằm sẵn trong lược đồ. Gộp thêm migration vào
-- file này thì PHẢI sửa số ở dòng đó.
-- BASELINE: V93
-- ============================================================

BEGIN;

-- ============================================================
-- 1. ENUM TYPES
-- ============================================================
CREATE TYPE user_status           AS ENUM ('active','inactive','suspended');
CREATE TYPE occupation            AS ENUM ('student','employed','other');
CREATE TYPE gender                AS ENUM ('male','female','other');
CREATE TYPE speaker_region        AS ENUM ('north','central','south');
CREATE TYPE config_value_type     AS ENUM ('int','bool','string');
CREATE TYPE audit_action          AS ENUM ('create','update','delete','import','export','assign','release','login');
CREATE TYPE script_status         AS ENUM ('pending_validation','validated','rejected','deactivated');
CREATE TYPE script_review_action  AS ENUM ('accepted','edited','rejected');
CREATE TYPE script_word_relation  AS ENUM ('semantic_equivalent','proper_noun');
CREATE TYPE task_type             AS ENUM ('recording','review','contribution','video');
-- task còn ba trạng thái. Đợt còn ba trạng thái và là HÀM của task, không bấm tay.
CREATE TYPE wave_status         AS ENUM ('open','in_progress','completed');
CREATE TYPE task_status           AS ENUM ('in_progress','completed','cancelled');
CREATE TYPE task_video_status     AS ENUM ('queued','in_review','reviewed','reassigned','cancelled');
-- 'completed' = người nhận đã đạt quota riêng; lượt giao vẫn còn hiệu lực (xem V17).
CREATE TYPE assignment_status     AS ENUM ('active','completed','reassigned','cancelled');
CREATE TYPE task_script_status    AS ENUM ('pending','completed','rejected','buffer','reported','skipped');
CREATE TYPE sentence_variant      AS ENUM ('code_switching','pure_vietnamese');
CREATE TYPE recording_status      AS ENUM ('qc_failed','pending_review','approved','rejected');
CREATE TYPE task_recording_status AS ENUM ('queued','reviewed','skipped');
CREATE TYPE review_decision       AS ENUM ('approved','rejected');
CREATE TYPE rejection_category    AS ENUM ('content','audio_quality','pronunciation','other');

-- Một hàng đợi chung cho MỌI câu văn bản (yêu cầu 2.1). Mỗi câu đi qua
-- hai chặng theo thứ tự: text_review -> recording. enqueued_at là mốc FIFO.
CREATE TYPE queue_stage           AS ENUM ('text_review','recording');
CREATE TYPE queue_state           AS ENUM ('queued','claimed','done','dropped');

-- đề xuất của Speaker trên một câu ĐÃ duyệt nội dung — báo lỗi (report) hoặc
-- kèm bản sửa (edit). Hàng chờ của Reviewer là truy vấn trên bảng script_proposal,
-- không phải một chặng của script_queue: đề xuất là VIỆC RIÊNG chờ quyết định,
-- không phải bước bắt buộc mà mọi câu đều phải đi qua.
CREATE TYPE proposal_kind         AS ENUM ('report','edit');
CREATE TYPE proposal_status       AS ENUM ('pending','accepted','rejected','deleted');
CREATE TYPE dataset_status        AS ENUM ('draft','released','archived');
CREATE TYPE dataset_file_format   AS ENUM ('json','csv');

-- Video hỗ trợ luồng cũ hai bước và luồng duyệt kết hợp.
CREATE TYPE source_video_status   AS ENUM
    ('queued','processing','ready_for_transcript_review','transcript_in_review',
     'ready_for_label_review','label_in_review','combined_in_review','approved','failed');

-- ============================================================
-- 2. SEQUENCES
-- ============================================================
-- audit_id: plain sequence (not IDENTITY) so it also works on
-- PostgreSQL < 17, where partitioned tables cannot own identity columns.
CREATE SEQUENCE audit_log_audit_id_seq;

-- Legacy global serial for old 9-digit script IDs. Giữ lại để dữ liệu cũ đọc được;
-- ID mới dùng 13 bộ đếm riêng bên dưới.
CREATE SEQUENCE script_serial_seq AS BIGINT START WITH 1;

-- 12 bộ đếm chính: 1/2 từ tiếng Anh x 3 chủ đề x 2 kiểu quan hệ.
-- Mỗi bộ đếm chạy độc lập, sinh phần serial 9 chữ số của script_id mới.
CREATE SEQUENCE script_serial_1_1_1 AS BIGINT START WITH 1;
CREATE SEQUENCE script_serial_1_1_2 AS BIGINT START WITH 1;
CREATE SEQUENCE script_serial_1_2_1 AS BIGINT START WITH 1;
CREATE SEQUENCE script_serial_1_2_2 AS BIGINT START WITH 1;
CREATE SEQUENCE script_serial_1_3_1 AS BIGINT START WITH 1;
CREATE SEQUENCE script_serial_1_3_2 AS BIGINT START WITH 1;
CREATE SEQUENCE script_serial_2_1_1 AS BIGINT START WITH 1;
CREATE SEQUENCE script_serial_2_1_2 AS BIGINT START WITH 1;
CREATE SEQUENCE script_serial_2_2_1 AS BIGINT START WITH 1;
CREATE SEQUENCE script_serial_2_2_2 AS BIGINT START WITH 1;
CREATE SEQUENCE script_serial_2_3_1 AS BIGINT START WITH 1;
CREATE SEQUENCE script_serial_2_3_2 AS BIGINT START WITH 1;

-- 13th counter: mọi câu có > 2 từ tiếng Anh dùng chung một dãy.
CREATE SEQUENCE script_serial_other AS BIGINT START WITH 1;

-- ============================================================
-- 3. TABLES  (FK dependency order)
-- ============================================================

-- ------------------------------------------------------------
-- USER / ACCESS
-- ------------------------------------------------------------
CREATE TABLE role (
    role_id     SMALLINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    role_name   VARCHAR(32)  NOT NULL UNIQUE,      -- [ERD] UNIQUE(role_name)
    description TEXT
);

CREATE TABLE app_user (
    user_id       BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    role_id       SMALLINT NOT NULL REFERENCES role(role_id),
    full_name     VARCHAR(255) NOT NULL,
    email         VARCHAR(255) NOT NULL UNIQUE,    -- [ERD] UNIQUE(email)
    phone         VARCHAR(32),
    password_hash VARCHAR(60)  NOT NULL,           -- bcrypt output = 60 chars
    status        user_status NOT NULL DEFAULT 'active',
    created_at    TIMESTAMPTZ NOT NULL DEFAULT now()
);

CREATE TABLE speaker_profile (                    -- 1 : 0..1 with app_user
    user_id       BIGINT PRIMARY KEY REFERENCES app_user(user_id) ON DELETE CASCADE,
    birth_year    SMALLINT CHECK (birth_year BETWEEN 1900 AND 2100),
    birth_place   VARCHAR(100),                   -- nơi sinh, chữ tự do
    province      VARCHAR(100),                   -- chữ tự do, KHÔNG gom nhóm được (xem region)
    -- Bản ERD đầu định suy vùng miền từ province thay vì lưu. Không làm được: province là ô
    -- chữ tự do và dữ liệu thật đã lệch nhau ('TP. Hồ Chí Minh' vs 'Thành phố Hồ Chí Minh'),
    -- nên suy ra sẽ sai mà trông như đúng. Lưu riêng, kiểu ENUM đảm bảo gom nhóm luôn cộng đủ.
    region        speaker_region,                 -- không bắt buộc (hồ sơ trước V27 chưa có)
    english_level NUMERIC(2,1) CHECK (english_level BETWEEN 0.0 AND 9.0),  -- IELTS band
    occupation    occupation,
    gender        gender,                         -- không bắt buộc (hồ sơ cũ chưa có)
    major         VARCHAR(100)                    -- chuyên ngành: IT | english | business ...
);

-- [V39] Nội dung bản cam kết, giữ theo phiên bản.
--
-- user_consent chỉ ghi `version`. Thiếu bảng này thì nội dung người ta đồng ý nằm trong
-- mã nguồn frontend: sửa một chữ bên đó là mọi người đã ký 'v1' bỗng "đã đồng ý" một văn
-- bản khác mà không để lại dấu vết. Với cam kết về dữ liệu sinh trắc giọng nói, phải đọc
-- lại được chính xác người thứ N đã đồng ý chữ gì.
--
-- Phiên bản đã có người đồng ý thì KHÔNG sửa và KHÔNG xoá — đổi chữ là phát hành bản mới.
CREATE TABLE consent_document (
    version        VARCHAR(32) PRIMARY KEY,
    title          VARCHAR(255) NOT NULL,
    body           TEXT         NOT NULL,
    effective_from DATE         NOT NULL,
    is_active      BOOLEAN      NOT NULL DEFAULT FALSE,   -- đúng MỘT bản hiệu lực mỗi lúc
    created_by     BIGINT       REFERENCES app_user(user_id) ON DELETE SET NULL,
    created_at     TIMESTAMPTZ  NOT NULL DEFAULT now(),
    CONSTRAINT ck_consent_document_body_not_blank CHECK (btrim(body) <> '')
);

-- Chỉ mục một phần: các bản is_active = false không vướng nhau.
CREATE UNIQUE INDEX uq_consent_document_active
    ON consent_document ((TRUE)) WHERE is_active;

-- Đồng ý trực tuyến (hoặc bản giấy đã ký tải lên) cho phép dùng giọng nói
-- vào mục đích nghiên cứu khoa học phi thương mại. Mỗi người một bản mới nhất.
--
-- version trỏ vào consent_document KHÔNG kèm CASCADE: bản cam kết đã có người ký thì
-- không được xoá, vì xoá nó là xoá bằng chứng người ta đã đồng ý điều gì.
CREATE TABLE user_consent (
    user_id       BIGINT PRIMARY KEY REFERENCES app_user(user_id) ON DELETE CASCADE,
    version       VARCHAR(32) NOT NULL REFERENCES consent_document(version),
    accepted_at   TIMESTAMPTZ NOT NULL DEFAULT now(),
    document_key  TEXT,                           -- file PDF/ảnh bản đã ký trong object storage
    document_name VARCHAR(255),
    signature_key VARCHAR(1024),                  -- ảnh chữ ký điện tử
    profile_snapshot JSONB,                        -- hồ sơ đúng thời điểm ký
    CONSTRAINT ck_user_consent_document
        CHECK (document_key IS NULL OR document_name IS NOT NULL)
);

-- Lịch sử chữ ký bất biến; user_consent vẫn giữ bản đồng ý mới nhất để tương thích API cũ.
CREATE TABLE user_consent_signature (
    signature_id     BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    user_id          BIGINT NOT NULL REFERENCES user_consent(user_id) ON DELETE RESTRICT,
    version          VARCHAR(32) NOT NULL REFERENCES consent_document(version) ON DELETE RESTRICT,
    accepted_at      TIMESTAMPTZ NOT NULL,
    signature_key    VARCHAR(1024) NOT NULL,
    profile_snapshot JSONB NOT NULL CHECK (jsonb_typeof(profile_snapshot) = 'object')
);
CREATE INDEX idx_user_consent_signature_user_version
    ON user_consent_signature (user_id, version, accepted_at DESC);

-- Chủ đề (domain) là dữ liệu, không còn là ENUM: Admin tạo, đổi tên, xóa mềm.
-- code là khóa bất biến và cũng là chữ số thứ 2 của script_id (id_digit) — đổi
-- code hoặc chữ số sẽ làm lệch toàn bộ mã câu cũ. Chỉ có 9 chữ số nên tối đa
-- 9 domain, kể cả domain đã xóa mềm (chữ số không tái sử dụng).
CREATE TABLE domain (
    code       TEXT PRIMARY KEY,                  -- bất biến, vd. ItTechnology
    name       TEXT NOT NULL,                     -- đổi được, vd. Công nghệ thông tin
    id_digit   CHAR(1) NOT NULL UNIQUE CHECK (id_digit BETWEEN '1' AND '9'),
    is_active  BOOLEAN NOT NULL DEFAULT TRUE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX uq_domain_active_name ON domain (lower(name)) WHERE is_active;

CREATE OR REPLACE FUNCTION fn_domain_immutable_columns() RETURNS trigger AS $$ BEGIN
    IF NEW.code IS DISTINCT FROM OLD.code THEN
        RAISE EXCEPTION 'domain.code is immutable';
    END IF;
    IF NEW.id_digit IS DISTINCT FROM OLD.id_digit THEN
        RAISE EXCEPTION 'domain.id_digit is immutable';
    END IF;
    RETURN NEW;
END $$ LANGUAGE plpgsql;

CREATE TRIGGER trg_domain_immutable
    BEFORE UPDATE OF code, id_digit ON domain
    FOR EACH ROW EXECUTE FUNCTION fn_domain_immutable_columns();

-- Domains a reviewer is qualified to validate (Admin cannot judge every domain).
CREATE TABLE user_domain (
    user_id     BIGINT NOT NULL REFERENCES app_user(user_id) ON DELETE CASCADE,
    domain      TEXT NOT NULL REFERENCES domain(code),
    assigned_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    PRIMARY KEY (user_id, domain)
);
CREATE INDEX idx_user_domain_domain ON user_domain (domain);

CREATE TABLE system_config (
    config_id    SMALLINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    config_key   VARCHAR(100) NOT NULL UNIQUE,
    config_value TEXT NOT NULL,
    CONSTRAINT ck_review_rounds_minimum CHECK (
        CASE WHEN config_key = 'review.rounds_required' THEN config_value::integer >= 2 ELSE TRUE END),
    value_type   config_value_type NOT NULL DEFAULT 'string',
    description  TEXT,
    updated_by   BIGINT REFERENCES app_user(user_id) ON DELETE SET NULL,  -- NULL = system
    updated_at   TIMESTAMPTZ NOT NULL DEFAULT now()
);

-- Partitioned audit log: PK must contain the partition key.
CREATE TABLE audit_log (
    audit_id    BIGINT NOT NULL DEFAULT nextval('audit_log_audit_id_seq'),
    changed_at  TIMESTAMPTZ NOT NULL DEFAULT now(),
    user_id     BIGINT REFERENCES app_user(user_id) ON DELETE SET NULL,  -- NULL = system action
    entity_type VARCHAR(50) NOT NULL,
    entity_id   VARCHAR(64) NOT NULL,   -- polymorphic: numeric ID or s_/r_ code
    action      audit_action NOT NULL,
    old_value   JSONB,
    new_value   JSONB,
    PRIMARY KEY (audit_id, changed_at)
) PARTITION BY RANGE (changed_at);

CREATE INDEX idx_audit_user      ON audit_log (user_id);
CREATE INDEX idx_audit_entity    ON audit_log (entity_type, entity_id);

-- ------------------------------------------------------------
-- IMPORT / SCRIPT
-- ------------------------------------------------------------
CREATE TABLE import_batch (
    batch_id     BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    imported_by  BIGINT NOT NULL REFERENCES app_user(user_id),
    file_name    TEXT NOT NULL,
    batch_name   TEXT NOT NULL,
    script_count INT NOT NULL DEFAULT 0,           -- counts sentence pairs, not file rows
    merged_into_batch_id BIGINT REFERENCES import_batch(batch_id) ON DELETE SET NULL,
    created_at   TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT ck_import_batch_count CHECK (script_count >= 0)
);

CREATE TABLE script_import_job (
    initial_wave_version TEXT,
    job_id      BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    submitted_by BIGINT NOT NULL REFERENCES app_user(user_id),
    file_name   VARCHAR(255) NOT NULL,
    file_key    VARCHAR(1024) NOT NULL,
    batch_name  VARCHAR(200),
    domain      VARCHAR(64),
    wave_id     BIGINT,
    buffer_qty  INT,
    status      VARCHAR(16) NOT NULL DEFAULT 'Queued',
    total       INT NOT NULL DEFAULT 0,
    processed   INT NOT NULL DEFAULT 0,
    result_json JSONB,
    error       TEXT,
    created_at  TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at  TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT ck_script_import_job_status CHECK (status IN ('Queued', 'Processing', 'Completed', 'Failed')),
    CONSTRAINT ck_script_import_job_counts CHECK (total >= 0 AND processed >= 0 AND processed <= total),
    CONSTRAINT ck_script_import_job_buffer CHECK (buffer_qty IS NULL OR buffer_qty BETWEEN 0 AND 10000)
);

CREATE INDEX idx_script_import_job_owner_created ON script_import_job (submitted_by, created_at DESC);
CREATE INDEX idx_script_import_job_queue ON script_import_job (status, created_at) WHERE status = 'Queued';

CREATE TABLE script (
    script_id       VARCHAR(16) PRIMARY KEY,       -- natural key: s_ + 9 legacy digits or 12 new digits
    cs_content      TEXT NOT NULL,                 -- code-switching sentence
    vi_content      TEXT NOT NULL,                 -- pure Vietnamese equivalent
    semantic_warning TEXT,                         -- AI báo lệch nghĩa; NULL = không có cảnh báo
    contributor_comment TEXT,
    status          script_status NOT NULL DEFAULT 'pending_validation',
    word_count      INT NOT NULL DEFAULT 0,
    en_word_count   INT NOT NULL DEFAULT 0,
    domain          TEXT NOT NULL REFERENCES domain(code),
    created_by      BIGINT NOT NULL REFERENCES app_user(user_id),
    import_batch_id BIGINT REFERENCES import_batch(batch_id),  -- NULL = manual entry
    -- Câu do tình nguyện viên đóng góp cho một task contribution; NULL với mọi nguồn khác.
    contribution_task_id BIGINT,
    -- Chiến dịch mà câu này được nhập vào; NULL = nhập độc lập, không thuộc đợt nào.
    wave_id BIGINT,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
    -- Legacy: s_ + 9 digits. New: s_ + 3 meaningful + 9 serial digits.
    CONSTRAINT ck_script_id_format  CHECK (script_id ~ '^s_([0-9]{9}|[0-9]{12})$'),
    -- ID digits must stay meaningful (teacher's rule):
    --   digit 1 (pos 3) = number of embedded English words
    --   digit 2 (pos 4) = domain.id_digit (1 IT / 2 education / 3 daily life,
    --                     new domains get 4..9)
    --   digit 3 (pos 5) = EN-VN relation: 2 if the script has any proper_noun
    --   row in script_word, else 1. The relation is stored per word in
    --   script_word, so all three digits are checked at COMMIT by the deferred
    --   constraint trigger trg_script_word_consistency (section 5).
    --   digits 4-12 = 9-digit counter serial for new IDs; old IDs keep their
    --   6-digit global serial after digit 3.
    CONSTRAINT ck_script_id_word_digit   CHECK (substr(script_id, 3, 1) = en_word_count::text),
    CONSTRAINT ck_script_word_counts CHECK (word_count >= 0
                                        AND en_word_count >= 0
                                        AND en_word_count <= word_count)
);

CREATE INDEX idx_script_status       ON script (status);        -- review/record queues
CREATE INDEX idx_script_domain       ON script (domain);
CREATE INDEX idx_script_created_by   ON script (created_by);
CREATE INDEX idx_script_import_batch ON script (import_batch_id);
CREATE INDEX idx_script_contribution_task ON script (contribution_task_id);
CREATE INDEX idx_script_wave ON script (wave_id);
CREATE UNIQUE INDEX uq_script_cs_content_md5 ON script (md5(cs_content));

-- One row per EMBEDDED ENGLISH word of script.cs_content, storing both sides
-- (English word + Vietnamese counterpart) and how they relate. Mirrors the
-- "alignment" block of input_text.json. Words without a row are Vietnamese.
CREATE TABLE script_word (
    script_id     VARCHAR(16) NOT NULL REFERENCES script(script_id) ON DELETE CASCADE,
    word_position SMALLINT NOT NULL,               -- 1-based position in cs_content
    en_word       VARCHAR(100) NOT NULL,
    vi_word       VARCHAR(100) NOT NULL,           -- = en_word when proper_noun
    relation      script_word_relation NOT NULL DEFAULT 'semantic_equivalent',
    PRIMARY KEY (script_id, word_position),
    CONSTRAINT ck_script_word_position CHECK (word_position >= 1),
    CONSTRAINT ck_script_word_proper   CHECK (relation <> 'proper_noun' OR vi_word = en_word)
);

CREATE TABLE script_error_reason (
    reason_id   SMALLINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    reason_code VARCHAR(50) NOT NULL UNIQUE,
    description TEXT,
    sort_order  INT NOT NULL DEFAULT 0,
    is_active   BOOLEAN NOT NULL DEFAULT TRUE     -- retriable by admin
);

CREATE TABLE script_review (
    script_review_id  BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,  -- surrogate; re-review allowed
    script_id         VARCHAR(16) NOT NULL REFERENCES script(script_id),
    user_id           BIGINT NOT NULL REFERENCES app_user(user_id),
    error_reason_id   SMALLINT REFERENCES script_error_reason(reason_id),
    action            script_review_action NOT NULL,
    edited_cs_content TEXT,
    edited_vi_content TEXT,
    comment           TEXT,
    reviewed_at       TIMESTAMPTZ NOT NULL DEFAULT now(),
    -- edits always apply to the sentence PAIR as a unit
    CONSTRAINT ck_script_review_edited CHECK (action <> 'edited'
        OR (edited_cs_content IS NOT NULL AND edited_vi_content IS NOT NULL)),
    CONSTRAINT ck_script_review_rejection_reason CHECK (action <> 'rejected'
        OR error_reason_id IS NOT NULL)
);

CREATE INDEX idx_script_review_script ON script_review (script_id);
CREATE INDEX idx_script_review_user   ON script_review (user_id);

-- TEAM_015 — ĐỀ XUẤT CÂU (yêu cầu 2.5): Speaker thấy một câu đã duyệt có vấn đề thì gửi
-- báo lỗi hoặc đề xuất bản sửa; đề xuất chờ nằm thẳng trong bảng này và hiện ra trong
-- hàng chờ của Reviewer — hệ thống không cần bước trung gian nào.
--
-- Chỉ áp dụng cho câu ĐÃ duyệt nội dung và CHƯA có bản ghi âm nào — sửa nội dung câu đã
-- thu sẽ làm transcript của bản ghi cũ không còn khớp âm thanh. Chốt này nằm trong
-- fn_script_proposal_guard, không chỉ ở service, vì lược đồ chỉ có một nguồn sự thật.
--
-- Mỗi câu tối đa MỘT đề xuất chờ (uq_script_proposal_pending): nhiều đề xuất song song
-- trên cùng một câu thì Reviewer không biết lấy bản nào làm gốc.
CREATE TABLE script_proposal (
    proposal_id         BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    script_id           VARCHAR(16) NOT NULL REFERENCES script(script_id),
    proposer_id         BIGINT NOT NULL REFERENCES app_user(user_id),
    kind                proposal_kind NOT NULL,

    -- kind = 'report': lý do lỗi lấy từ script_error_reason.
    error_reason_id     SMALLINT REFERENCES script_error_reason(reason_id),
    comment             TEXT,

    -- kind = 'edit': bản sửa đề xuất, sửa là sửa cả CẶP như bảng script_review.
    -- proposed_alignment là lời giải Anh–Việt của bản sửa; bỏ trống thì giữ các dòng
    -- script_word hiện có của câu.
    proposed_cs_content TEXT,
    proposed_vi_content TEXT,
    proposed_alignment  JSONB,

    -- Bản nháp Reviewer lưu trước khi chốt. Duyệt đề xuất đọc bản này thay vì tin
    -- vào nội dung client gửi kèm ở bước quyết định.
    draft_cs_content    TEXT,
    draft_vi_content    TEXT,
    draft_alignment     JSONB,
    draft_saved_by      BIGINT REFERENCES app_user(user_id),
    draft_saved_at      TIMESTAMPTZ,

    status              proposal_status NOT NULL DEFAULT 'pending',
    decided_by          BIGINT REFERENCES app_user(user_id),
    decided_at          TIMESTAMPTZ,
    decision_note       TEXT,
    created_at          TIMESTAMPTZ NOT NULL DEFAULT now(),

    CONSTRAINT ck_script_proposal_report_reason CHECK (kind <> 'report'
        OR error_reason_id IS NOT NULL),
    CONSTRAINT ck_script_proposal_edit_pair CHECK (kind <> 'edit'
        OR (proposed_cs_content IS NOT NULL AND proposed_vi_content IS NOT NULL)),
    -- Quyết định xong thì phải có mốc thời gian; chưa quyết định thì chưa có mốc.
    CONSTRAINT ck_script_proposal_decision CHECK ((status = 'pending') = (decided_at IS NULL))
);

-- Hàng chờ Reviewer: chỉ đề xuất đang chờ mới tính là đang chờ, nên cả hai index
-- đều là index một phần. đề xuất chờ tính theo thứ tự FIFO (created_at).
CREATE UNIQUE INDEX uq_script_proposal_pending ON script_proposal (script_id) WHERE status = 'pending';
CREATE INDEX idx_script_proposal_queue ON script_proposal (created_at) WHERE status = 'pending';


-- ------------------------------------------------------------
-- WAVE / TASK
-- ------------------------------------------------------------
-- A wave is the planning unit created by the Task Manager for a
-- collection period (typically 1-2 weeks / month).
-- domain = chủ đề của cả đợt. Một đợt chỉ đi trên MỘT chủ đề;
-- trg_task_wave_domain chặn gắn task khác chủ đề vào đợt này.
CREATE TABLE wave (
    wave_id   BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    wave_name VARCHAR(255) NOT NULL,
    domain        TEXT NOT NULL REFERENCES domain(code),
    target_qty    INT NOT NULL DEFAULT 0,
    status        wave_status NOT NULL DEFAULT 'open',
    created_by    BIGINT NOT NULL REFERENCES app_user(user_id),
    assigned_to   BIGINT REFERENCES app_user(user_id) ON DELETE SET NULL,
    created_at    TIMESTAMPTZ NOT NULL DEFAULT now(),
    buffer_qty    INT NOT NULL DEFAULT 0,
    imported_qty  INT NOT NULL DEFAULT 0,
    merged_into_wave_id BIGINT
);

ALTER TABLE script
    ADD CONSTRAINT fk_script_wave
    FOREIGN KEY (wave_id) REFERENCES wave(wave_id) ON DELETE SET NULL;

CREATE INDEX idx_wave_created_by ON wave (created_by);
CREATE INDEX idx_wave_status     ON wave (status);
CREATE INDEX idx_wave_assigned_to ON wave (assigned_to);
CREATE INDEX idx_wave_domain     ON wave (domain);

-- Speaker đăng ký tham gia một chiến dịch ("Đợt" ở FE) — không giới hạn số người.
CREATE TABLE wave_registration (
    wave_id   BIGINT NOT NULL REFERENCES wave(wave_id) ON DELETE CASCADE,
    speaker_id    BIGINT NOT NULL REFERENCES app_user(user_id) ON DELETE CASCADE,
    registered_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    PRIMARY KEY (wave_id, speaker_id)
);
CREATE INDEX idx_wave_registration_speaker ON wave_registration (speaker_id);

-- wave_id is NULL for standalone tasks (created outside any wave,
-- attached to a wave later, or detached back). Deleting a wave
-- keeps its tasks: FK is ON DELETE SET NULL; use the wave-scoped
-- detach endpoint to remove a task from a wave without deleting it.
-- domain = chủ đề của nhiệm vụ. Task độc lập thì tự do; task gắn
-- vào đợt thì phải trùng chủ đề với đợt (trg_task_wave_domain).
CREATE TABLE task (
    task_id      BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    wave_id  BIGINT REFERENCES wave(wave_id) ON DELETE SET NULL,
    warehouse_wave_only BOOLEAN NOT NULL DEFAULT FALSE,
    created_by   BIGINT NOT NULL REFERENCES app_user(user_id),
    assigned_manager_id BIGINT REFERENCES app_user(user_id) ON DELETE SET NULL,
    import_batch_id BIGINT REFERENCES import_batch(batch_id) ON DELETE SET NULL,
    recording_task_id BIGINT,
    contribution_task_id BIGINT,
    task_type    task_type NOT NULL,
    domain       TEXT NOT NULL REFERENCES domain(code),
    description  TEXT,
    target_qty   INT NOT NULL CHECK (target_qty > 0),
    start_date   DATE,
    deadline     TIMESTAMPTZ,
    -- true: quá hạn là chặn nộp (không chỉ cảnh báo). Đổi hạn gia hạn mở lại.
    enforce_deadline BOOLEAN NOT NULL DEFAULT FALSE,
    imported_qty     INT NOT NULL DEFAULT 0,
    status       task_status NOT NULL DEFAULT 'in_progress',
    created_at   TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT ck_task_review_pair_source CHECK (
        (recording_task_id IS NULL AND contribution_task_id IS NULL)
        OR (task_type = 'review' AND NOT (recording_task_id IS NOT NULL AND contribution_task_id IS NOT NULL))
    )
);

CREATE INDEX idx_task_wave ON task (wave_id);
CREATE INDEX idx_task_domain   ON task (domain);
-- Màn hình của Manager lọc task theo người được Admin giao (V47).
CREATE INDEX idx_task_assigned_manager
    ON task (assigned_manager_id) WHERE assigned_manager_id IS NOT NULL;
-- Một task thu âm chỉ được ghép với MỘT task duyệt, và ngược lại (V52, V68).
CREATE UNIQUE INDEX uq_task_review_recording_pair
    ON task (recording_task_id) WHERE recording_task_id IS NOT NULL AND task_type = 'review';
CREATE UNIQUE INDEX uq_task_review_contribution_pair
    ON task (contribution_task_id) WHERE contribution_task_id IS NOT NULL;

-- script đứng trước task trong file nên khoá ngoại thêm sau.
ALTER TABLE script
    ADD CONSTRAINT fk_script_contribution_task
    FOREIGN KEY (contribution_task_id) REFERENCES task(task_id) ON DELETE SET NULL;

CREATE TABLE task_assignment (
    assignment_id     BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,  -- surrogate: keeps history
    task_id           BIGINT NOT NULL REFERENCES task(task_id) ON DELETE CASCADE,
    user_id           BIGINT NOT NULL REFERENCES app_user(user_id),
    assigned_at       TIMESTAMPTZ NOT NULL DEFAULT now(),
    first_completed_at TIMESTAMPTZ,
    assignment_status assignment_status NOT NULL DEFAULT 'active',
    -- Chỉ tiêu riêng của người nhận. NULL = lượt giao cũ trước V12, đọc lên thì
    -- chia đều task.target_qty cho số người nhận. Tổng quota do service bảo đảm
    -- không vượt target_qty; Reviewer có thể không còn cặp câu chưa duyệt.
    target_qty        INT,
    CONSTRAINT ck_task_assignment_target_qty
        CHECK (target_qty IS NULL OR target_qty >= 0)
);

-- Một task giao được cho NHIỀU người cùng lúc. Chỉ tiêu target_qty là của
-- CẢ NHÓM (không nhân theo số người), nên quota đợt vẫn cộng đúng một lần.
-- Mỗi người nhận có quota riêng trong task_assignment.target_qty.
-- Ràng buộc còn lại: cùng một người không được có hai lượt giao còn hiệu lực trên một
-- task. V17: Completed vẫn là lượt giao còn hiệu lực (đã đạt quota nhưng chưa rời task),
-- nên index phải chặn trùng trên cả Active lẫn Completed.
CREATE UNIQUE INDEX uq_task_assignment_active_user
    ON task_assignment (task_id, user_id)
    WHERE assignment_status IN ('active', 'completed');
CREATE INDEX idx_task_assignment_user ON task_assignment (user_id);

CREATE TABLE task_script (
    task_script_id  BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    task_id         BIGINT NOT NULL REFERENCES task(task_id) ON DELETE CASCADE,
    script_id       VARCHAR(16) NOT NULL REFERENCES script(script_id),
    assignee_user_id BIGINT REFERENCES app_user(user_id),   -- Speaker được gán mục này; NULL = chưa gán / task duyệt
    status          task_script_status NOT NULL DEFAULT 'pending',
    pronunciation_flagged BOOLEAN NOT NULL DEFAULT FALSE,
    included_at     TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX idx_task_script_script ON task_script (script_id);
CREATE INDEX idx_task_script_assignee ON task_script (assignee_user_id);

-- NHIỀU SPEAKER ĐƯỢC DÙNG CHUNG MỘT CẶP CÂU: mỗi Speaker một dòng, cùng cặp câu
-- vẫn có thể xuất hiện cho Speaker khác. Dòng chưa gán ai thì chỉ một dòng mỗi câu.
CREATE UNIQUE INDEX uq_task_script_assignee
    ON task_script (task_id, script_id, assignee_user_id)
    WHERE assignee_user_id IS NOT NULL;
CREATE UNIQUE INDEX uq_task_script_unassigned
    ON task_script (task_id, script_id)
    WHERE assignee_user_id IS NULL;

ALTER TABLE script_proposal
    ADD COLUMN report_task_script_id BIGINT
        REFERENCES task_script(task_script_id) ON DELETE SET NULL;

ALTER TABLE script_proposal
    ADD COLUMN review_task_id BIGINT REFERENCES task(task_id) ON DELETE SET NULL;

CREATE UNIQUE INDEX uq_script_proposal_report_task_script
    ON script_proposal (report_task_script_id)
    WHERE report_task_script_id IS NOT NULL;
CREATE INDEX idx_script_proposal_review_task
    ON script_proposal (review_task_id) WHERE review_task_id IS NOT NULL;

-- Named pools keep original script IDs and provenance; task assignment remains the
-- source of truth for whether a sentence is currently reserved.
CREATE TABLE free_batch (
    free_batch_id BIGINT GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    name          VARCHAR(200) NOT NULL CHECK (btrim(name) <> ''),
    domain        VARCHAR(64),
    created_by    BIGINT NOT NULL REFERENCES app_user(user_id),
    created_at    TIMESTAMPTZ NOT NULL DEFAULT now(),
    migrated_at   TIMESTAMPTZ
);

CREATE TABLE free_batch_script (
    free_batch_id BIGINT NOT NULL REFERENCES free_batch(free_batch_id) ON DELETE CASCADE,
    script_id     VARCHAR(16) NOT NULL REFERENCES script(script_id) ON DELETE RESTRICT,
    added_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
    PRIMARY KEY (free_batch_id, script_id)
);

CREATE UNIQUE INDEX uq_free_batch_script_script ON free_batch_script (script_id);

CREATE TABLE free_batch_source (
    free_batch_source_id BIGINT GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    free_batch_id        BIGINT NOT NULL REFERENCES free_batch(free_batch_id) ON DELETE CASCADE,
    source_free_batch_id BIGINT REFERENCES free_batch(free_batch_id) ON DELETE RESTRICT,
    source_wave_id       BIGINT REFERENCES wave(wave_id) ON DELETE RESTRICT,
    CONSTRAINT ck_free_batch_source_one_source CHECK (
        (source_free_batch_id IS NOT NULL) <> (source_wave_id IS NOT NULL))
);
CREATE UNIQUE INDEX uq_free_batch_source_batch
    ON free_batch_source (free_batch_id, source_free_batch_id)
    WHERE source_free_batch_id IS NOT NULL;
CREATE UNIQUE INDEX uq_free_batch_source_wave
    ON free_batch_source (free_batch_id, source_wave_id)
    WHERE source_wave_id IS NOT NULL;

-- Serialize task assignment against Free Batch eligibility checks without changing
-- existing task assignment rules.
CREATE OR REPLACE FUNCTION fn_lock_script_for_task_item()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
    PERFORM 1 FROM script WHERE script_id = NEW.script_id FOR UPDATE;
    RETURN NEW;
END $$;

CREATE TRIGGER trg_lock_script_for_task_item
    BEFORE INSERT OR UPDATE OF task_id, script_id, status ON task_script
    FOR EACH ROW EXECUTE FUNCTION fn_lock_script_for_task_item();

-- TEAM_010 — HÀNG ĐỢI CHUNG cho mọi câu văn bản (yêu cầu 2.1).
--
-- Một câu đi qua hai chặng theo thứ tự:
--   1. text_review — chờ người duyệt nội dung (1 lượt). Admin nhập file, người dùng
--      đóng góp và báo lỗi đều đi vào đây.
--   2. recording   — đã duyệt nội dung, chờ người ghi âm (2 bản cs + vi).
--
-- Hàng được sinh bởi TRIGGER, không phải bởi code: script vừa INSERT hoặc chuyển
-- sang pending_validation thì tự có mặt trong hàng đợi. Đó là điều kiện để không
-- câu nào lọt qua được việc duyệt (giống cách trạng thái bản ghi do trigger chốt).
--
-- enqueued_at là mốc FIFO. claim là hàm fn_queue_claim_next dùng FOR UPDATE SKIP
-- LOCKED, nên hai người KHÔNG THỂ nhận cùng một câu (yêu cầu 3.2). claim có hạn
-- (claim_expires_at) để người mở rồi bỏ ngang không giữ câu vĩnh viễn.
CREATE TABLE script_queue (
    queue_id         BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    script_id        VARCHAR(16) NOT NULL REFERENCES script(script_id) ON DELETE CASCADE,
    stage            queue_stage NOT NULL,

    -- Mốc vào hàng đợi = thứ tự FIFO. Tách khỏi script.created_at vì một câu có thể
    -- quay lại hàng đợi nhiều lần (audio bị từ chối), mỗi lần là một mốc mới.
    enqueued_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
    state            queue_state NOT NULL DEFAULT 'queued',

    -- Người đang giữ câu. NULL = chưa ai nhận. Hết hạn thì ai cũng claim lại được.
    claimed_by       BIGINT REFERENCES app_user(user_id) ON DELETE SET NULL,
    claimed_at       TIMESTAMPTZ,
    claim_expires_at TIMESTAMPTZ,

    -- Task duyệt văn bản đã giao câu này cho người đó (yêu cầu 2.2: chia lô 100 câu/người).
    -- NULL = câu đang nằm trong hàng đợi chung, ai cũng lấy được.
    task_id          BIGINT REFERENCES task(task_id) ON DELETE CASCADE,

    CONSTRAINT ck_script_queue_claim CHECK (
        (state = 'claimed' AND claimed_by IS NOT NULL AND claim_expires_at IS NOT NULL) OR
        state <> 'claimed')
);

-- FIFO: chỉ đọc hàng đang mở (queued/claimed), xếp theo enqueued_at.
CREATE INDEX idx_script_queue_pick
    ON script_queue (stage, state, enqueued_at) WHERE state IN ('queued','claimed');
-- Truy tìm nhanh "câu này đang ở chặng nào".
CREATE INDEX idx_script_queue_script ON script_queue (script_id, stage);
-- Hết hạn: index phục vụ việc quét lại hàng đã claim quá hạn.
CREATE INDEX idx_script_queue_claim_expiry
    ON script_queue (claim_expires_at) WHERE state = 'claimed';
CREATE INDEX idx_script_queue_task ON script_queue (task_id) WHERE task_id IS NOT NULL;

-- Một câu chỉ được có MỘT hàng đang mở trong mỗi chặng. Câu bị bỏ (state='dropped')
-- hay đã xong (state='done') thì được tạo hàng mới ở lần sau.
CREATE UNIQUE INDEX uq_script_queue_open
    ON script_queue (script_id, stage) WHERE state IN ('queued','claimed');

-- ------------------------------------------------------------
-- RECORDING / REVIEW  (the two protagonists)
-- ------------------------------------------------------------
CREATE TABLE recording (
    recording_id     VARCHAR(64) PRIMARY KEY,      -- natural key: r_cs_/r_vi_ + 9 or 12 digits (+ _u<speaker>) (+ _tN)
    sentence_variant sentence_variant NOT NULL,
    script_id        VARCHAR(16) NOT NULL REFERENCES script(script_id),
    speaker_id       BIGINT NOT NULL REFERENCES app_user(user_id),
    task_id          BIGINT REFERENCES task(task_id) ON DELETE SET NULL,  -- NULL = ad-hoc
    cloud_link       VARCHAR(1024) NOT NULL UNIQUE,   -- 3rd-party object storage link
    audio_format     VARCHAR(10) NOT NULL DEFAULT 'wav',
    status           recording_status NOT NULL DEFAULT 'pending_review',
    duration_sec     NUMERIC(8,2) NOT NULL CHECK (duration_sec > 0),
    qc_metrics       JSONB,                        -- auto-QC result at upload; NULL until run

    -- TEAM_010 (yêu cầu 2.4): dấu vết của nút "Chỉ xóa audio" và "Xóa hoàn toàn".
    --
    -- CỐ Ý KHÔNG ghi thành một hàng `review`: hai hành động này là quyết định dứt điểm
    -- của người duyệt, KHÔNG phải một phiếu bầu. Ghi vào review sẽ làm lệch bộ đếm
    -- 3 lượt và kích hoạt trg_review_majority — có thể kéo câu về hàng đợi duyệt nội
    -- dung một cách không mong muốn.
    discarded_at     TIMESTAMPTZ,
    discarded_by     BIGINT REFERENCES app_user(user_id),
    discard_note     TEXT,

    recorded_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT ck_recording_id_format CHECK
        (recording_id ~ '^r_(cs|vi)_([0-9]{9}|[0-9]{12})(_u[1-9][0-9]*)?(_t([2-9]|[1-9][0-9]+))?$'),
    -- sentence_variant must mirror the prefix
    CONSTRAINT ck_recording_variant_prefix CHECK (
        (sentence_variant = 'code_switching'   AND recording_id ~ '^r_cs_') OR
        (sentence_variant = 'pure_vietnamese' AND recording_id ~ '^r_vi_')),
    -- the serial inside recording_id must equal the script's serial:
    -- legacy 9 digits or new 12 digits, same as substr(script_id, 3)
    CONSTRAINT ck_recording_script_serial CHECK
        (regexp_replace(recording_id, '^r_(cs|vi)_([0-9]{9}|[0-9]{12})(_u[1-9][0-9]*)?(_t([2-9]|[1-9][0-9]+))?$', '\2')
         = substr(script_id, 3))
);

CREATE INDEX idx_recording_script  ON recording (script_id);
CREATE INDEX idx_recording_speaker ON recording (speaker_id);
CREATE INDEX idx_recording_task    ON recording (task_id);
CREATE INDEX idx_recording_status  ON recording (status);

-- at most ONE active (pending_review/approved) recording per (script, variant, speaker):
-- blocks concurrent retakes racing HasActiveRecording + CountTakes checks. Speaker khác
-- được thu cùng câu; mỗi người có bản riêng.
CREATE UNIQUE INDEX uq_recording_active_variant
    ON recording (script_id, sentence_variant, speaker_id) WHERE status IN ('pending_review', 'approved');

-- Hàng chờ của task duyệt. [TEAM_018] Không chỉ Task Manager thêm tay/autoFill: khi Speaker nộp
-- một bản ghi 'pending_review' thuộc task có đợt X, hệ thống tự thêm bản ghi vào MỌI task duyệt
-- chưa huỷ của đợt X (RecordingService → TaskProgressTracker, cùng transaction với lúc lưu bản ghi).
CREATE TABLE task_recording (
    task_id      BIGINT NOT NULL REFERENCES task(task_id) ON DELETE CASCADE,
    recording_id VARCHAR(64) NOT NULL REFERENCES recording(recording_id),
    status       task_recording_status NOT NULL DEFAULT 'queued',
    included_at  TIMESTAMPTZ NOT NULL DEFAULT now(),
    PRIMARY KEY (task_id, recording_id)
);

CREATE INDEX idx_task_recording_recording ON task_recording (recording_id);

CREATE TABLE rejection_reason (
    reason_id   SMALLINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    reason_code VARCHAR(50) NOT NULL UNIQUE,
    category    rejection_category NOT NULL,
    description TEXT,
    is_active   BOOLEAN NOT NULL DEFAULT TRUE
);

CREATE TABLE review (
    review_id    BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    recording_id VARCHAR(64) NOT NULL REFERENCES recording(recording_id),
    reviewer_id  BIGINT NOT NULL REFERENCES app_user(user_id),
    task_id      BIGINT REFERENCES task(task_id) ON DELETE SET NULL,   -- NULL = spot-check
    review_round SMALLINT NOT NULL CHECK (review_round >= 1),
    decision     review_decision NOT NULL,
    is_blind     BOOLEAN NOT NULL DEFAULT TRUE,
    comment      TEXT,
    checklist_version VARCHAR(32),
    checklist_results JSONB,
    reviewed_at  TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT ck_review_checklist_pair CHECK (
        (checklist_version IS NULL AND checklist_results IS NULL) OR
        (checklist_version IS NOT NULL AND checklist_results IS NOT NULL)
    ),
    UNIQUE (recording_id, review_round),   -- one reviewer per slot
    UNIQUE (recording_id, reviewer_id)     -- same reviewer cannot review twice
);
CREATE INDEX idx_review_reviewer ON review (reviewer_id);
CREATE INDEX idx_review_task     ON review (task_id);

CREATE TABLE review_rejection_reason (
    review_id BIGINT NOT NULL REFERENCES review(review_id) ON DELETE CASCADE,
    reason_id SMALLINT NOT NULL REFERENCES rejection_reason(reason_id),
    PRIMARY KEY (review_id, reason_id)
);

-- ------------------------------------------------------------
-- AI_REVIEW  [V24]
-- ------------------------------------------------------------
-- Bang chung cua moi luot MAY phan ban ghi: transcript ASR doc duoc, van ban
-- dang ra phai doc, va ti le sai tu (WER).
--
-- CO Y khong nhet vao review.comment: comment la cho nguoi viet cho nguoi doc,
-- con day la du lieu may sinh ra va can truy van duoc.
--
-- LUAT: hai Reviewer nguoi duyet truoc. Cung ket qua thi trigger chot ngay o luot 2
-- va may khong tham gia. Chi khi hai nguoi LECH nhau thi may moi vao lam phieu thu
-- ba de pha the. Vi la nguoi pha the, may luon phai quyet: khong co "bo quyen", nen
-- review_id la NOT NULL.
CREATE TABLE ai_review (
    ai_review_id  BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    recording_id  VARCHAR(64)  NOT NULL REFERENCES recording(recording_id),
    review_id     BIGINT       NOT NULL REFERENCES review(review_id) ON DELETE CASCADE,
    model         VARCHAR(120) NOT NULL,            -- ASR model name
    transcript    TEXT         NOT NULL,            -- what ASR heard
    expected_text TEXT         NOT NULL,            -- normalised script text compared against
    -- (9,4) not (6,4): WER is never capped at 1, so a long garbage transcript
    -- pushes the ratio far above 1 and that signal is kept, not clamped.
    wer           NUMERIC(9,4) NOT NULL,            -- diacritics kept
    wer_folded    NUMERIC(9,4) NOT NULL,            -- diacritics folded; the lower of the two decides
    verdict       VARCHAR(12)  NOT NULL,
    analyzed_at   TIMESTAMPTZ  NOT NULL DEFAULT now(),
    details       JSONB,                            -- thresholds used + explanation

    CONSTRAINT ck_ai_review_verdict
        CHECK (verdict IN ('approved', 'rejected')),
    CONSTRAINT ck_ai_review_wer_range
        CHECK (wer >= 0 AND wer_folded >= 0)
);

CREATE INDEX idx_ai_review_recording ON ai_review (recording_id, analyzed_at DESC);

-- ------------------------------------------------------------
-- DATASET
-- ------------------------------------------------------------
CREATE TABLE dataset (
    dataset_id      BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    dataset_name    VARCHAR(100) NOT NULL,
    version         VARCHAR(32) NOT NULL,
    description     TEXT,
    filter_criteria JSONB,                          -- reproducible selection
    status          dataset_status NOT NULL DEFAULT 'draft',
    released_by     BIGINT REFERENCES app_user(user_id),      -- NULL until released
    released_at     TIMESTAMPTZ,                             -- NULL until released
    file_key        VARCHAR(255) UNIQUE,                     -- generated on release
    file_format     dataset_file_format,
    recording_count INT NOT NULL DEFAULT 0 CHECK (recording_count >= 0),
    created_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
    UNIQUE (dataset_name, version),
    CONSTRAINT ck_dataset_release CHECK (status <> 'released'
        OR (released_by IS NOT NULL AND released_at IS NOT NULL
            AND file_key IS NOT NULL AND file_format IS NOT NULL))
);

CREATE INDEX idx_dataset_filter ON dataset USING GIN (filter_criteria);

CREATE TABLE IF NOT EXISTS dataset_release_snapshot (
    dataset_id BIGINT PRIMARY KEY REFERENCES dataset(dataset_id) ON DELETE CASCADE,
    recordings JSONB NOT NULL
);

CREATE TABLE dataset_recording (
    dataset_id   BIGINT NOT NULL REFERENCES dataset(dataset_id) ON DELETE CASCADE,
    recording_id VARCHAR(64) NOT NULL REFERENCES recording(recording_id),
    included_at  TIMESTAMPTZ NOT NULL DEFAULT now(),
    PRIMARY KEY (dataset_id, recording_id)
);
CREATE INDEX idx_dataset_recording_recording ON dataset_recording (recording_id);

-- ------------------------------------------------------------
-- SOURCE CORPUS (YouTube conversation audio)
-- Corpus riêng, KHÔNG ép về cặp câu [cs, vi] như bảng recording.
-- ------------------------------------------------------------
CREATE TABLE source_video (
    source_video_id  BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    youtube_url      VARCHAR(1024) NOT NULL UNIQUE,   -- link đã chuẩn hoá, chống gửi trùng
    youtube_video_id VARCHAR(32),
    title            VARCHAR(500),
    duration_sec     NUMERIC(10,2) CHECK (duration_sec IS NULL OR duration_sec > 0),
    audio_key        VARCHAR(1024),                   -- file WAV nguồn trong kho S3/MinIO
    transcript       TEXT,                            -- bản phiên âm gốc của ASR
    status           source_video_status NOT NULL DEFAULT 'queued',
    error_message    TEXT,                            -- lỗi gần nhất để Admin xem
    processing_token UUID,
    heartbeat_at     TIMESTAMPTZ,
    next_retry_at    TIMESTAMPTZ,
    attempts         INT NOT NULL DEFAULT 0 CHECK (attempts >= 0),
    submitted_by     BIGINT NOT NULL REFERENCES app_user(user_id),
    claimed_by       BIGINT REFERENCES app_user(user_id),
    claim_expires_at TIMESTAMPTZ,                     -- hết hạn thì video quay lại hàng đợi
    transcript_assigned_to BIGINT REFERENCES app_user(user_id),
    labels_assigned_to BIGINT REFERENCES app_user(user_id),
    transcript_reviewed_by BIGINT REFERENCES app_user(user_id),
    transcript_reviewed_at TIMESTAMPTZ,
    labels_reviewed_by BIGINT REFERENCES app_user(user_id),
    labels_reviewed_at TIMESTAMPTZ,
    quality_checklist_version VARCHAR(32),
    quality_checklist_results JSONB,
    approved_at      TIMESTAMPTZ,
    created_at       TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at       TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT ck_source_video_approved CHECK (
        status <> 'approved'
        OR (approved_at IS NOT NULL AND audio_key IS NOT NULL)),
    CONSTRAINT ck_source_video_quality_checklist_pair CHECK (
        (quality_checklist_version IS NULL AND quality_checklist_results IS NULL) OR
        (quality_checklist_version IS NOT NULL AND quality_checklist_results IS NOT NULL
         AND jsonb_typeof(quality_checklist_results) = 'object')),
    CONSTRAINT ck_source_video_claim CHECK (
        status NOT IN ('transcript_in_review','label_in_review','combined_in_review')
        OR claimed_by IS NOT NULL)
);

-- Cùng một video có thể được dán bằng watch / youtu.be / shorts; cột id chặn trùng.
CREATE UNIQUE INDEX uq_source_video_youtube ON source_video (youtube_video_id)
    WHERE youtube_video_id IS NOT NULL;
CREATE INDEX idx_source_video_recent ON source_video (created_at DESC, source_video_id DESC);
CREATE INDEX idx_source_video_status ON source_video (status, created_at);
CREATE INDEX idx_source_video_submitter_status ON source_video (submitted_by, status);

CREATE TABLE source_segment (
    source_segment_id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    source_video_id   BIGINT NOT NULL REFERENCES source_video(source_video_id) ON DELETE CASCADE,
    position          INT NOT NULL CHECK (position > 0),
    start_sec         NUMERIC(10,3) NOT NULL CHECK (start_sec >= 0),
    end_sec           NUMERIC(10,3) NOT NULL CHECK (end_sec > start_sec),
    text              TEXT NOT NULL CHECK (btrim(text) <> ''),
    tagged_text       TEXT,
    alignment         JSONB,                                    -- alignment từng từ do LLM trả, nội bộ
    label_suggestion_source VARCHAR(32),
    label_needs_review BOOLEAN NOT NULL DEFAULT TRUE,
    language          VARCHAR(8) CHECK (language IN ('vi','en')),  -- NULL = chưa gán nhãn
    clip_key          VARCHAR(1024),                               -- chỉ có sau khi duyệt
    UNIQUE (source_video_id, position)
);

CREATE TABLE learned_word (
    word        VARCHAR(64) PRIMARY KEY,
    vi_votes    INT NOT NULL DEFAULT 0 CHECK (vi_votes >= 0),
    en_votes    INT NOT NULL DEFAULT 0 CHECK (en_votes >= 0),
    name_votes  INT NOT NULL DEFAULT 0 CHECK (name_votes >= 0),
    updated_at  TIMESTAMPTZ NOT NULL DEFAULT now()
);

CREATE TABLE task_video (
    task_id          BIGINT NOT NULL REFERENCES task(task_id) ON DELETE CASCADE,
    source_video_id  BIGINT NOT NULL REFERENCES source_video(source_video_id) ON DELETE RESTRICT,
    reviewer_user_id BIGINT REFERENCES app_user(user_id),
    labels_reviewer_user_id BIGINT REFERENCES app_user(user_id),
    status           task_video_status NOT NULL DEFAULT 'queued',
    included_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
    PRIMARY KEY (task_id, source_video_id)
);
CREATE UNIQUE INDEX uq_active_task_video ON task_video (source_video_id)
    WHERE status IN ('queued','in_review');

-- ============================================================
-- 4. AUDIT_LOG MONTHLY PARTITIONS (2025-01 .. 2027-12)
--    Covers the whole capstone (09/2026 - 03/2027) with room to spare.
--    Extend yearly, or manage with pg_partman / cron.
-- ============================================================
DO $$ DECLARE
    d DATE;
BEGIN
    FOR i IN 0..35 LOOP
        d := DATE '2025-01-01' + (i * INTERVAL '1 month');
        EXECUTE format(
            'CREATE TABLE IF NOT EXISTS audit_log_%s PARTITION OF audit_log
             FOR VALUES FROM (%L) TO (%L)',
            to_char(d, 'YYYY_MM'), d, d + INTERVAL '1 month');
    END LOOP;
END $$;

-- Safety net: if the date ever passes the last monthly partition above
-- (2027-12), audited INSERT/UPDATE on script, wave and task would fail
-- with "no partition found". Rows landing here are caught instead.
-- Before creating a new monthly partition, move any rows out of the default
-- partition that fall in that month (or use pg_partman).
CREATE TABLE audit_log_default PARTITION OF audit_log DEFAULT;

-- ============================================================
-- 5. TRIGGER FUNCTIONS  (rules the ERD marks "trigger-enforced")
-- ============================================================

-- auto-touch updated_at
CREATE OR REPLACE FUNCTION fn_touch_updated_at() RETURNS trigger AS $$ BEGIN
    NEW.updated_at := now();
    RETURN NEW;
END $$ LANGUAGE plpgsql;

CREATE TRIGGER trg_script_touch        BEFORE UPDATE ON script
    FOR EACH ROW EXECUTE FUNCTION fn_touch_updated_at();
CREATE TRIGGER trg_system_config_touch BEFORE UPDATE ON system_config
    FOR EACH ROW EXECUTE FUNCTION fn_touch_updated_at();
CREATE TRIGGER trg_source_video_touch  BEFORE UPDATE ON source_video
    FOR EACH ROW EXECUTE FUNCTION fn_touch_updated_at();

-- [ERD / WAVE] Wave creators must be Admin or Task Manager.
-- Task creators must be Task Manager.
-- Task Manager tự lập kế hoạch cho đợt của mình nên cũng được
-- tạo chiến dịch. Việc gán đợt cho ai vẫn do trg_task_creator_assigned
-- kiểm tra tầng dưới (task trong đợt do đúng người được giao đợt tạo).
CREATE OR REPLACE FUNCTION fn_require_task_manager_creator() RETURNS trigger AS $$
DECLARE
    v_role_name VARCHAR(32);
BEGIN
    SELECT r.role_name
      INTO v_role_name
      FROM app_user u
      JOIN role r ON r.role_id = u.role_id
     WHERE u.user_id = NEW.created_by;

    IF TG_TABLE_NAME = 'wave' THEN
        IF v_role_name IS DISTINCT FROM 'admin'
           AND v_role_name IS DISTINCT FROM 'task_manager' THEN
            RAISE EXCEPTION 'wave creator (user %) must have admin or task_manager role', NEW.created_by;
        END IF;
    ELSIF TG_TABLE_NAME = 'task' THEN
        IF v_role_name IS DISTINCT FROM 'admin'
           AND v_role_name IS DISTINCT FROM 'task_manager' THEN
            RAISE EXCEPTION 'task creator (user %) must have admin or task_manager role', NEW.created_by;
        END IF;
    END IF;

    RETURN NEW;
END $$ LANGUAGE plpgsql;

CREATE TRIGGER trg_wave_creator_role
    BEFORE INSERT OR UPDATE OF created_by ON wave
    FOR EACH ROW EXECUTE FUNCTION fn_require_task_manager_creator();

CREATE TRIGGER trg_task_creator_role
    BEFORE INSERT OR UPDATE OF created_by ON task
    FOR EACH ROW EXECUTE FUNCTION fn_require_task_manager_creator();


-- [TEAM_001 / ERD / TASK] A Task Manager creates tasks only inside waves the
-- Admin assigned to them; Admin may create tasks in any assigned wave. A wave
-- with assigned_to NULL accepts no tasks yet.
-- The service layer returns a friendly 422 first; this trigger is the safety net.
CREATE OR REPLACE FUNCTION fn_validate_task_creator_assigned() RETURNS trigger AS $$
DECLARE
    v_assigned_to BIGINT;
    v_creator_role VARCHAR(32);
    v_actor_role VARCHAR(32);
BEGIN
    IF TG_OP = 'UPDATE' AND NEW.wave_id IS DISTINCT FROM OLD.wave_id THEN
        SELECT r.role_name
          INTO v_actor_role
          FROM app_user u
          JOIN role r ON r.role_id = u.role_id
         WHERE u.user_id = NULLIF(current_setting('app.user_id', true), '')::BIGINT;

        IF v_actor_role = 'admin' OR (v_actor_role = 'task_manager' AND EXISTS (
            SELECT 1 FROM wave src JOIN wave dst ON dst.wave_id = NEW.wave_id
            WHERE src.wave_id = OLD.wave_id
              AND src.assigned_to = NULLIF(current_setting('app.user_id', true), '')::BIGINT
              AND dst.assigned_to = src.assigned_to
        )) THEN
            RETURN NEW;
        END IF;
    END IF;

    -- Standalone task: no wave assignment rule applies.
    IF NEW.wave_id IS NULL THEN
        RETURN NEW;
    END IF;

    SELECT c.assigned_to
      INTO v_assigned_to
      FROM wave c
     WHERE c.wave_id = NEW.wave_id;

    IF NOT FOUND THEN
        RAISE EXCEPTION 'wave % does not exist', NEW.wave_id;
    END IF;

    IF v_assigned_to IS DISTINCT FROM NEW.created_by THEN
        SELECT r.role_name
          INTO v_creator_role
          FROM app_user u
          JOIN role r ON r.role_id = u.role_id
         WHERE u.user_id = NEW.created_by;

        IF v_creator_role IS DISTINCT FROM 'admin' THEN
            RAISE EXCEPTION
                'task creator (user %) must be the assigned task manager (user %) or an admin of wave %',
                NEW.created_by, v_assigned_to, NEW.wave_id;
        END IF;
    END IF;

    RETURN NEW;
END $$ LANGUAGE plpgsql;

CREATE TRIGGER trg_task_creator_assigned
    BEFORE INSERT OR UPDATE OF wave_id, created_by ON task
    FOR EACH ROW EXECUTE FUNCTION fn_validate_task_creator_assigned();

-- [TEAM_003 / WAVE] A task may only join a wave of the SAME domain.
-- Một đợt đi trên một chủ đề, nên không gắn được nhiệm vụ chủ đề khác vào —
-- nếu không, báo cáo cuối đợt sẽ trộn nhiều chủ đề và số liệu sai nghĩa.
-- Standalone task (wave_id NULL) has no wave to compare against.
-- The service layer returns a friendly 422 first; this trigger is the safety net.
CREATE OR REPLACE FUNCTION fn_validate_task_wave_domain() RETURNS trigger AS $$
DECLARE
    v_wave_domain TEXT;
BEGIN
    -- Detached task: any domain is fine.
    IF NEW.wave_id IS NULL THEN
        RETURN NEW;
    END IF;

    SELECT c.domain
      INTO v_wave_domain
      FROM wave c
     WHERE c.wave_id = NEW.wave_id;

    IF NOT FOUND THEN
        RAISE EXCEPTION 'wave % does not exist', NEW.wave_id;
    END IF;

    IF NEW.domain IS DISTINCT FROM v_wave_domain THEN
        RAISE EXCEPTION
            'task % domain % must match wave % domain %',
            NEW.task_id, NEW.domain, NEW.wave_id, v_wave_domain;
    END IF;

    RETURN NEW;
END $$ LANGUAGE plpgsql;

CREATE TRIGGER trg_task_wave_domain
    BEFORE INSERT OR UPDATE OF wave_id, domain ON task
    FOR EACH ROW EXECUTE FUNCTION fn_validate_task_wave_domain();

-- [TEAM_003 / WAVE] Changing a wave's domain must not orphan its tasks:
-- all attached tasks have to follow, otherwise the wave would keep tasks of
-- a different domain (and trg_task_wave_domain would then block the update
-- with a message about the wrong task). Reject instead of silently detaching.
CREATE OR REPLACE FUNCTION fn_validate_wave_domain_change() RETURNS trigger AS $$
DECLARE
    v_mismatched INT;
BEGIN
    IF NEW.domain IS NOT DISTINCT FROM OLD.domain THEN
        RETURN NEW;
    END IF;

    SELECT COUNT(*) INTO v_mismatched
      FROM task t
     WHERE t.wave_id = NEW.wave_id
       AND t.domain IS DISTINCT FROM NEW.domain;

    IF v_mismatched > 0 THEN
        RAISE EXCEPTION
            'wave % still has % task(s) of another domain; move or detach them before changing its domain',
            NEW.wave_id, v_mismatched;
    END IF;

    RETURN NEW;
END $$ LANGUAGE plpgsql;

CREATE TRIGGER trg_wave_domain_change
    BEFORE UPDATE OF domain ON wave
    FOR EACH ROW EXECUTE FUNCTION fn_validate_wave_domain_change();


-- [ERD / WAVE] assigned_to must be a Task Manager (or NULL).
CREATE OR REPLACE FUNCTION fn_validate_wave_assigned_to() RETURNS trigger AS $$
DECLARE
    v_role_name VARCHAR(32);
BEGIN
    IF NEW.assigned_to IS NOT NULL THEN
        SELECT r.role_name INTO v_role_name
        FROM app_user u JOIN role r ON r.role_id = u.role_id
        WHERE u.user_id = NEW.assigned_to;

        IF v_role_name IS DISTINCT FROM 'task_manager' THEN
            RAISE EXCEPTION 'assigned_to user % must have task_manager role', NEW.assigned_to;
        END IF;
    END IF;
    RETURN NEW;
END $$ LANGUAGE plpgsql;

CREATE TRIGGER trg_wave_assigned_to_role
    BEFORE INSERT OR UPDATE OF assigned_to ON wave
    FOR EACH ROW EXECUTE FUNCTION fn_validate_wave_assigned_to();

-- [ERD / USER_DOMAIN] A script may only become 'validated' after an
-- accepted/edited SCRIPT_REVIEW by a user qualified for the script's domain.
-- Admin is qualified for every domain; other roles need a matching user_domain row.
CREATE OR REPLACE FUNCTION fn_script_validated_by_domain_reviewer() RETURNS trigger AS $$ BEGIN
    IF NEW.status = 'validated'
       AND (TG_OP = 'INSERT' OR OLD.status IS DISTINCT FROM 'validated') THEN
        IF NOT EXISTS (
            SELECT 1
              FROM script_review sr
              JOIN app_user u ON u.user_id = sr.user_id
              JOIN role r ON r.role_id = u.role_id
             WHERE sr.script_id = NEW.script_id
               AND sr.action IN ('accepted','edited')
               AND (TG_OP = 'INSERT' OR sr.reviewed_at >= OLD.updated_at)
               AND (r.role_name = 'admin'
                    OR (r.role_name = 'task_manager' AND sr.action = 'accepted'
                        AND NEW.created_by = sr.user_id AND NEW.contribution_task_id IS NULL
                        AND EXISTS (SELECT 1 FROM import_batch b
                                     WHERE b.batch_id = NEW.import_batch_id AND b.imported_by = sr.user_id))
                    OR EXISTS (
                        SELECT 1 FROM user_domain ud
                         WHERE ud.user_id = sr.user_id
                           AND ud.domain = NEW.domain))
        ) THEN
            RAISE EXCEPTION
                'script % cannot be validated: no accepted/edited review by a reviewer qualified for domain % after last reset',
                NEW.script_id, NEW.domain;
        END IF;
    END IF;
    RETURN NEW;
END $$ LANGUAGE plpgsql;

CREATE TRIGGER trg_script_validated_domain
    BEFORE INSERT OR UPDATE OF status ON script
    FOR EACH ROW EXECUTE FUNCTION fn_script_validated_by_domain_reviewer();

-- [ERD / SCRIPT_WORD] script_id digits must agree with script_word:
--   digit 1 = number of English words = COUNT(script_word rows)
--   digit 3 = 2 if any word is proper_noun, else 1
-- Deferred to COMMIT so a script and its words can be inserted in any order
-- inside one transaction (import / edit-regenerate).
CREATE OR REPLACE FUNCTION fn_script_word_consistency() RETURNS trigger AS $$
DECLARE
    v_script_id VARCHAR(16);
    v_en_count  INT;
    v_domain_digit CHAR(1);
    v_has_proper BOOLEAN;
    v_expected_relation CHAR(1);
BEGIN
    IF TG_TABLE_NAME = 'script' THEN
        v_script_id := NEW.script_id;
    ELSIF TG_OP = 'DELETE' THEN
        v_script_id := OLD.script_id;
    ELSE
        v_script_id := NEW.script_id;
    END IF;

    SELECT s.en_word_count, d.id_digit
      INTO v_en_count, v_domain_digit
      FROM script s
      JOIN domain d ON d.code = s.domain
     WHERE s.script_id = v_script_id;
    IF NOT FOUND THEN
        RETURN NULL;   -- script was deleted (words cascade); nothing to check
    END IF;

    IF substr(v_script_id, 4, 1) <> v_domain_digit THEN
        RAISE EXCEPTION 'script %: id digit 2 must be % (domain digit)',
            v_script_id, v_domain_digit;
    END IF;

    IF (SELECT COUNT(*) FROM script_word WHERE script_id = v_script_id) <> v_en_count THEN
        RAISE EXCEPTION 'script %: en_word_count % does not match number of script_word rows',
            v_script_id, v_en_count;
    END IF;

    SELECT COALESCE(bool_or(relation = 'proper_noun'), FALSE)
      INTO v_has_proper
      FROM script_word WHERE script_id = v_script_id;
    v_expected_relation := CASE WHEN v_has_proper THEN '2' ELSE '1' END;

    IF substr(v_script_id, 5, 1) <> v_expected_relation THEN
        RAISE EXCEPTION 'script %: id digit 3 must be % (relation derived from script_word)',
            v_script_id, v_expected_relation;
    END IF;
    RETURN NULL;
END $$ LANGUAGE plpgsql;

CREATE CONSTRAINT TRIGGER trg_script_word_consistency
    AFTER INSERT OR UPDATE OR DELETE ON script_word
    DEFERRABLE INITIALLY DEFERRED
    FOR EACH ROW EXECUTE FUNCTION fn_script_word_consistency();

CREATE CONSTRAINT TRIGGER trg_script_consistency
    AFTER INSERT OR UPDATE OF en_word_count, domain ON script
    DEFERRABLE INITIALLY DEFERRED
    FOR EACH ROW EXECUTE FUNCTION fn_script_word_consistency();

-- ============================================================
-- TEAM_010 — HÀNG ĐỢI CHUNG (yêu cầu 2.1, 2.2, 3.1, 3.2)
-- ============================================================

-- Hàng đợi do TRIGGER quản lý, không phải code. Lý do: câu vừa được Admin nhập hàng
-- loạt hay người dùng vừa đóng góp phải CÓ mặt trong hàng đợi ngay, kể cả khi
-- đường ghi đó là SQL thẳng. Nếu để service tự thêm hàng thì mọi đường ghi bỏ qua
-- service đều tạo câu không ai duyệt.
CREATE OR REPLACE FUNCTION fn_script_queue_sync() RETURNS trigger AS $$ BEGIN
    IF NEW.status = 'pending_validation' THEN
        -- Vào chặng duyệt nội dung. Dùng 'queued' chứ không claim có chủ: ai đó sẽ
        -- tự lấy sau. ON CONFLICT DO NOTHING vì câu có thể đã có hàng đang mở.
        INSERT INTO script_queue (script_id, stage, state)
        VALUES (NEW.script_id, 'text_review', 'queued')
        ON CONFLICT (script_id, stage) WHERE state IN ('queued','claimed')
        DO NOTHING;

    ELSIF NEW.status = 'validated' THEN
        -- Đã qua duyệt nội dung: đóng hàng chặng 1. Không còn chặng ghi âm —
        -- câu thuộc gói cố định của Speaker trong task_script.
        UPDATE script_queue
           SET state = 'dropped'
         WHERE script_id = NEW.script_id AND stage = 'text_review' AND state IN ('queued','claimed');

    ELSIF NEW.status IN ('rejected', 'deactivated') THEN
        -- Câu hỏng hoặc đã xoá: rút khỏi mọi chặng, không ai nhận nữa.
        UPDATE script_queue
           SET state = 'dropped'
         WHERE script_id = NEW.script_id AND state IN ('queued','claimed');
    END IF;

    RETURN NEW;
END $$ LANGUAGE plpgsql;

CREATE TRIGGER trg_script_queue_sync
    AFTER INSERT OR UPDATE OF status ON script
    FOR EACH ROW EXECUTE FUNCTION fn_script_queue_sync();

-- ============================================================
-- TEAM_015 — ĐỀ XUẤT CÂU (báo lỗi / đề xuất sửa) đi vào hàng chờ Reviewer
-- ============================================================
-- Ba bất biến giữ bằng trigger, cùng lý do với hàng đợi chung: đường ghi SQL
-- thẳng cũng phải tuân, không chỉ đường ghi qua service.

-- 1. Câu nhận đề xuất phải ĐANG CHỜ THU: đã duyệt nội dung. Sửa nội dung sau khi
--    đã thu sẽ làm transcript của bản ghi cũ lệch âm thanh; báo lỗi thì vẫn gửi được.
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

CREATE TRIGGER trg_script_proposal_guard
    BEFORE INSERT ON script_proposal
    FOR EACH ROW EXECUTE FUNCTION fn_script_proposal_guard();

-- 2. Câu bị loại khỏi kho thì đề xuất đang chờ của nó tự đóng — không để lại mục
--    treo mãi trong hàng chờ Reviewer. Đóng như một quyết định "từ chối" của hệ
--    thống (decided_by NULL), kèm lý do trong decision_note.
CREATE OR REPLACE FUNCTION fn_script_proposal_close_on_script() RETURNS trigger AS $$ BEGIN
    IF NEW.status IN ('rejected','deactivated') AND OLD.status IS DISTINCT FROM NEW.status THEN
        UPDATE script_proposal
           SET status = 'rejected',
               decided_at = now(),
               decision_note = 'Câu đã bị loại khỏi kho nên đề xuất tự đóng.'
         WHERE script_id = NEW.script_id AND status = 'pending';
    END IF;

    RETURN NEW;
END $$ LANGUAGE plpgsql;

CREATE TRIGGER trg_script_proposal_close_on_script
    AFTER UPDATE OF status ON script
    FOR EACH ROW EXECUTE FUNCTION fn_script_proposal_close_on_script();

-- Claim một câu cho một người, NGAY TRONG LÀ 1 TRANSACTION.
--
-- SKIP LOCKED là mấu chốt của yêu cầu 3.2: khi hai người gọi cùng lúc, transaction
-- thứ nhất khoá hàng, thứ hai BỎ QUA hàng đó và lấy câu khác — thay vì đứng chờ
-- rồi nhận trùng. Không có SKIP LOCKED thì "không cho 2 người cùng load 1 câu"
-- chỉ có thể đảm bảo ở lúc upload, mà đến lúc đó đã quá muộn cho người đã đọc.
--
-- Hết hạn: claim của người bỏ ngang được nhặt lại sau claim_ttl phút, nếu không
-- thì một câu có thể bị giữ vĩnh viễn chỉ vì ai đó bấm nhầm rồi đóng tab.
CREATE OR REPLACE FUNCTION fn_queue_claim_next(
    p_user_id   BIGINT,
    p_stage     queue_stage,
    p_task_id   BIGINT DEFAULT NULL,
    p_ttl_minutes INT DEFAULT NULL
) RETURNS TABLE (
    script_id     VARCHAR,
    queue_id      BIGINT,
    enqueued_at   TIMESTAMPTZ,
    claim_expires_at TIMESTAMPTZ
) AS $$
DECLARE
    v_ttl    INT;
    v_row    script_queue%ROWTYPE;
    v_wave BIGINT;
BEGIN
    SELECT COALESCE(NULLIF(config_value, '')::int, 30)
      INTO v_ttl
      FROM system_config WHERE config_key = 'queue.claim_ttl_minutes';
    IF v_ttl IS NULL OR v_ttl < 1 THEN
        v_ttl := 30;
    END IF;
    v_ttl := COALESCE(p_ttl_minutes, v_ttl);

    -- Chặng ghi âm làm việc theo CHIẾN DỊCH: câu của mọi task thu âm trong cùng đợt
    -- đều phát chung cho những Speaker đang nhận việc của đợt. Task độc lập (wave
    -- NULL) vẫn giới hạn trong chính nó.
    IF p_task_id IS NOT NULL THEN
        SELECT t.wave_id INTO v_wave FROM task t WHERE t.task_id = p_task_id;
    END IF;

    SELECT q.* INTO v_row
      FROM script_queue q
      JOIN script s ON s.script_id = q.script_id
     WHERE q.stage = p_stage
       AND s.status = CASE q.stage
                         WHEN 'text_review' THEN 'pending_validation'::script_status
                         ELSE 'validated'::script_status
                       END
       -- Chưa ai giữ, đã hết hạn, hoặc chính người này đang giữ: câu đã load lên
       -- màn hình của họ phải trả lại cho họ để thu nốt biến thể còn thiếu. Chỉ chặng
       -- ghi âm mới trả claim của chính mình — chặng duyệt văn bản phải đi tiếp.
       AND (
            q.state = 'queued'
            OR (q.state = 'claimed'
                AND (q.claim_expires_at <= now()
                     OR (q.stage = 'recording' AND q.claimed_by = p_user_id)))
       )
       -- Người này đã có đủ hai bản chờ duyệt/đạt thì câu không còn việc cho họ;
       -- lọc ngay trong SQL để không đốt hết số lần thử của vòng lặp gọi hàm.
       AND NOT (
            q.stage = 'recording'
            AND EXISTS (SELECT 1 FROM recording r
                         WHERE r.script_id = q.script_id
                           AND r.speaker_id = p_user_id
                           AND r.sentence_variant = 'code_switching'
                           AND r.status IN ('pending_review', 'approved'))
            AND EXISTS (SELECT 1 FROM recording r
                         WHERE r.script_id = q.script_id
                           AND r.speaker_id = p_user_id
                           AND r.sentence_variant = 'pure_vietnamese'
                           AND r.status IN ('pending_review', 'approved'))
       )
       -- Task script đang hoạt động hoặc dự phòng không được lấy từ luồng tự do ngoài task.
       AND (
            p_task_id IS NOT NULL
            OR q.stage <> 'recording'
            OR NOT EXISTS (
                SELECT 1
                  FROM task_script ts
                  JOIN task t ON t.task_id = ts.task_id
                 WHERE ts.script_id = q.script_id
                   AND ts.status IN ('pending', 'buffer')
                   AND t.task_type = 'recording'
                   AND t.status <> 'cancelled'
            )
       )
       -- Chặng nào cũng phải tôn trọng p_task_id, nhưng cách "thuộc task" khác nhau:
       --   duyệt văn bản -> task gắn thẳng vào hàng (q.task_id), do lô của Task Manager.
       --   ghi âm       -> task gắn qua bảng trung gian task_script, vì một câu có thể
       --                   nằm trong nhiều task cùng lúc.
       -- Bỏ điều kiện này thì p_task_id trở thành vô nghĩa: mọi hàng đều task_id NULL
       -- ở chặng ghi âm nên câu ngoài task cũng lọt vào.
       AND (
            p_task_id IS NULL
            OR CASE q.stage
                 WHEN 'text_review' THEN (
                     q.task_id IS NULL
                     OR q.task_id = p_task_id
                     OR EXISTS (SELECT 1 FROM task_assignment a
                                 WHERE a.task_id = q.task_id
                                   AND a.user_id = p_user_id
                                   AND a.assignment_status IN ('active', 'completed'))
                 )
                 ELSE EXISTS (
                     SELECT 1
                       FROM task_script ts
                       JOIN task t ON t.task_id = ts.task_id
                      WHERE ts.script_id = q.script_id
                        AND ts.status = 'pending'
                        AND (ts.assignee_user_id IS NULL OR ts.assignee_user_id = p_user_id)
                        AND t.task_type = 'recording'
                        AND t.status <> 'cancelled'
                        AND (t.task_id = p_task_id
                             OR (v_wave IS NOT NULL AND t.wave_id = v_wave))
                 )
               END
           )
      ORDER BY q.enqueued_at, q.queue_id
     FOR UPDATE OF q SKIP LOCKED
     LIMIT 1;

    IF NOT FOUND THEN
        RETURN;
    END IF;

    UPDATE script_queue
       SET state = 'claimed',
           claimed_by = p_user_id,
           claimed_at = now(),
           claim_expires_at = now() + make_interval(mins => v_ttl)
     WHERE script_queue.queue_id = v_row.queue_id;

    RETURN QUERY
    SELECT v_row.script_id, v_row.queue_id, v_row.enqueued_at,
           now() + make_interval(mins => v_ttl);
END $$ LANGUAGE plpgsql;

-- Claim cả lô cho một task duyệt văn bản (yêu cầu 2.2: 100 câu/người).
-- Gán task_id ngay khi claim để câu đó gắn với đúng người được giao.
CREATE OR REPLACE FUNCTION fn_queue_claim_batch(
    p_task_id    BIGINT,
    p_user_id    BIGINT,
    p_count      INT,
    p_stage      queue_stage DEFAULT 'text_review'
) RETURNS SETOF VARCHAR AS $$
DECLARE
    v_claimed VARCHAR;
BEGIN
    FOR i IN 1..p_count LOOP
        SELECT c.script_id INTO v_claimed
          FROM fn_queue_claim_next(p_user_id, p_stage, p_task_id) c;

        EXIT WHEN v_claimed IS NULL;

        UPDATE script_queue
           SET task_id = p_task_id
         WHERE script_id = v_claimed AND stage = p_stage AND claimed_by = p_user_id;

        RETURN NEXT v_claimed;
    END LOOP;
END $$ LANGUAGE plpgsql;

-- Đóng claim: câu đã xong việc (done) hoặc trả lại hàng đợi (queued).
--
-- p_from cho biết được phép chuyển TỪ trạng thái nào. Không có nó thì chỉ chuyển
-- được từ 'claimed', và bản ghi bị từ chối sẽ không quay lại được hàng đợi — vì hàng
-- của nó đã ở 'done' từ lúc câu được thu đủ.
--
-- p_requeue_at_end đẩy câu xuống CUỐI hàng đợi (đặt lại mốc FIFO) thay vì giữ nguyên
-- chỗ cũ. Cần cho mọi trường hợp "lấy được nhưng không dùng được": nếu trả về chỗ
-- cũ thì câu đó vẫn đứng đầu hàng đợi và bị claim lại ngay lập tức, mãi mãi.
CREATE OR REPLACE FUNCTION fn_queue_release(
    p_script_id VARCHAR,
    p_stage     queue_stage,
    p_state     queue_state DEFAULT 'queued',
    p_from      queue_state DEFAULT 'claimed',
    p_requeue_at_end BOOLEAN DEFAULT FALSE
) RETURNS INT AS $$
DECLARE
    v_count INT;
BEGIN
    UPDATE script_queue
       SET state = p_state,
           enqueued_at = CASE WHEN p_requeue_at_end THEN now() ELSE enqueued_at END,
           claimed_by = NULL,
           claimed_at = NULL,
           claim_expires_at = NULL
     WHERE script_id = p_script_id
       AND stage = p_stage
       AND state = p_from;

    GET DIAGNOSTICS v_count = ROW_COUNT;
    RETURN v_count;
END $$ LANGUAGE plpgsql;

-- Đưa câu trở lại hàng đợi ghi âm sau khi bản ghi bị loại: hàng cũ đang 'done' thì
-- chuyển về 'queued', chưa có hàng thì tạo mới. Mốc FIFO đặt lại là lúc bị loại, nên
-- câu bị từ chối được thu lại ở lượt sau chứ không nhảy về đầu hàng đợi cũ.
CREATE OR REPLACE FUNCTION fn_queue_requeue(
    p_script_id VARCHAR,
    p_stage     queue_stage DEFAULT 'recording'
) RETURNS INT AS $$
DECLARE
    v_moved INT;
BEGIN
    v_moved := fn_queue_release(p_script_id, p_stage, 'queued', 'done', TRUE);

    IF v_moved = 0 THEN
        v_moved := fn_queue_release(p_script_id, p_stage, 'queued', 'claimed', TRUE);
    END IF;

    IF v_moved = 0 THEN
        INSERT INTO script_queue (script_id, stage, state)
        VALUES (p_script_id, p_stage, 'queued')
        ON CONFLICT (script_id, stage) WHERE state IN ('queued','claimed')
        DO NOTHING;
        v_moved := 1;
    END IF;

    RETURN v_moved;
END $$ LANGUAGE plpgsql;

-- [ERD] reviewer_id must NOT equal recording's speaker_id
CREATE OR REPLACE FUNCTION fn_review_no_self_review() RETURNS trigger AS $$ DECLARE
    v_speaker BIGINT;
BEGIN
    SELECT speaker_id INTO v_speaker FROM recording WHERE recording_id = NEW.recording_id;
    IF v_speaker = NEW.reviewer_id THEN
        RAISE EXCEPTION 'self-review blocked: user % is the speaker of %', NEW.reviewer_id, NEW.recording_id;
    END IF;
    RETURN NEW;
END $$ LANGUAGE plpgsql;

CREATE TRIGGER trg_review_no_self BEFORE INSERT OR UPDATE ON review
    FOR EACH ROW EXECUTE FUNCTION fn_review_no_self_review();

-- [ERD] pair rule: one script pair = ONE speaker PER ATTEMPT (same take, same session).
-- NHIỀU SPEAKER được thu cùng một cặp câu; mỗi người có bản ghi riêng. Ràng buộc
-- chống trùng nằm ở uq_recording_active_variant (script, variant, speaker).

-- [ERD] only APPROVED recordings may join a dataset
CREATE OR REPLACE FUNCTION fn_dataset_recording_approved_only() RETURNS trigger AS $$ DECLARE
    v_status recording_status;
BEGIN
    SELECT status INTO v_status FROM recording WHERE recording_id = NEW.recording_id;
    IF v_status IS DISTINCT FROM 'approved' THEN
        RAISE EXCEPTION 'recording % is not approved (status: %)', NEW.recording_id, v_status;
    END IF;
    RETURN NEW;
END $$ LANGUAGE plpgsql;

CREATE TRIGGER trg_dataset_recording_approved BEFORE INSERT ON dataset_recording
    FOR EACH ROW EXECUTE FUNCTION fn_dataset_recording_approved_only();

-- [ERD] dataset immutability: cannot modify recordings of a released or archived dataset
CREATE OR REPLACE FUNCTION fn_validate_dataset_recording_modification() RETURNS trigger AS $$
DECLARE
    v_ds_status dataset_status;
    v_ds_id     BIGINT;
BEGIN
    v_ds_id := COALESCE(NEW.dataset_id, OLD.dataset_id);
    SELECT status INTO v_ds_status FROM dataset WHERE dataset_id = v_ds_id;

    IF v_ds_status = 'released' THEN
        RAISE EXCEPTION 'dataset % is already released and cannot be modified', v_ds_id;
    ELSIF v_ds_status = 'archived' THEN
        RAISE EXCEPTION 'dataset % is archived and cannot be modified', v_ds_id;
    END IF;

    RETURN COALESCE(NEW, OLD);
END $$ LANGUAGE plpgsql;

CREATE TRIGGER trg_dataset_recording_immutable
    BEFORE INSERT OR UPDATE OR DELETE ON dataset_recording
    FOR EACH ROW EXECUTE FUNCTION fn_validate_dataset_recording_modification();

-- [ERD] after independent reviews, final status = majority decision (reads review.rounds_required from config)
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

CREATE TRIGGER trg_review_majority AFTER INSERT ON review
    FOR EACH ROW EXECUTE FUNCTION fn_review_majority_status();

-- [ERD] task-script: domain match and script validated check for recording tasks
CREATE OR REPLACE FUNCTION fn_validate_task_script() RETURNS trigger AS $$
DECLARE
    v_task_type     task_type;
    v_task_domain   TEXT;
    v_script_domain TEXT;
    v_script_status script_status;
BEGIN
    SELECT task_type, domain INTO v_task_type, v_task_domain FROM task WHERE task_id = NEW.task_id;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'task % does not exist', NEW.task_id;
    END IF;

    IF v_task_type <> 'recording' THEN
        RAISE EXCEPTION 'cannot attach script % to non-recording task % (task_type: %)',
            NEW.script_id, NEW.task_id, v_task_type;
    END IF;

    SELECT domain, status INTO v_script_domain, v_script_status FROM script WHERE script_id = NEW.script_id;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'script % does not exist', NEW.script_id;
    END IF;

    IF v_task_domain <> v_script_domain THEN
        RAISE EXCEPTION 'task % domain (%) does not match script % domain (%)',
            NEW.task_id, v_task_domain, NEW.script_id, v_script_domain;
    END IF;

    IF v_script_status <> 'validated' THEN
        RAISE EXCEPTION 'script % must be validated to attach to recording task % (status: %)',
            NEW.script_id, NEW.task_id, v_script_status;
    END IF;

    RETURN NEW;
END $$ LANGUAGE plpgsql;

CREATE TRIGGER trg_task_script_validation
    BEFORE INSERT OR UPDATE OF task_id, script_id ON task_script
    FOR EACH ROW EXECUTE FUNCTION fn_validate_task_script();

-- [ERD] task assignment role check: speaker for recording task, reviewer for review task
CREATE OR REPLACE FUNCTION fn_validate_task_assignment_role() RETURNS trigger AS $$
DECLARE
    v_task_type task_type;
    v_role_name VARCHAR(32);
    v_status    user_status;
BEGIN
    SELECT task_type INTO v_task_type FROM task WHERE task_id = NEW.task_id;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'task % does not exist', NEW.task_id;
    END IF;

    SELECT r.role_name, u.status INTO v_role_name, v_status
      FROM app_user u
      JOIN role r ON r.role_id = u.role_id
     WHERE u.user_id = NEW.user_id;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'user % does not exist', NEW.user_id;
    END IF;

    IF v_status <> 'active' THEN
        RAISE EXCEPTION 'user % is not active (status: %)', NEW.user_id, v_status;
    END IF;

    IF v_task_type IN ('recording', 'contribution') AND v_role_name NOT IN ('speaker', 'reviewer') THEN
        RAISE EXCEPTION 'recording/contribution task % can only be assigned to a speaker or reviewer (user % has role %)',
            NEW.task_id, NEW.user_id, v_role_name;
    ELSIF v_task_type = 'review' AND v_role_name <> 'reviewer' THEN
        RAISE EXCEPTION 'review task % can only be assigned to a reviewer (user % has role %)',
            NEW.task_id, NEW.user_id, v_role_name;
    END IF;

    RETURN NEW;
END $$ LANGUAGE plpgsql;

CREATE TRIGGER trg_task_assignment_role
    BEFORE INSERT OR UPDATE OF task_id, user_id ON task_assignment
    FOR EACH ROW EXECUTE FUNCTION fn_validate_task_assignment_role();

-- ------------------------------------------------------------
-- Generic audit trigger. Usage: attach per table with
--   (entity_name, pk_column_name) args. The acting user is read
--   from the session GUC — set it per transaction from .NET:
--       SET LOCAL app.user_id = '42';
-- 'import'/'export'/'assign'/'release'/'login' actions are
-- logged explicitly by the application.
-- ------------------------------------------------------------
CREATE OR REPLACE FUNCTION fn_audit() RETURNS trigger AS $$ DECLARE
    v_entity TEXT := TG_ARGV[0];
    v_pk     TEXT := TG_ARGV[1];
    v_user   BIGINT := NULLIF(current_setting('app.user_id', true), '')::bigint;
BEGIN
    INSERT INTO audit_log (user_id, entity_type, entity_id, action, old_value, new_value)
    VALUES (
        v_user,
        v_entity,
        CASE WHEN TG_OP = 'DELETE' THEN to_jsonb(OLD) ->> v_pk
             ELSE to_jsonb(NEW) ->> v_pk END,
        (CASE TG_OP WHEN 'INSERT' THEN 'create'
                    WHEN 'UPDATE' THEN 'update'
                    ELSE 'delete' END)::audit_action,
        CASE WHEN TG_OP = 'INSERT' THEN NULL ELSE to_jsonb(OLD) - 'password_hash' END,
        CASE WHEN TG_OP = 'DELETE' THEN NULL ELSE to_jsonb(NEW) - 'password_hash' END
    );
    RETURN NULL;   -- AFTER trigger
END $$ LANGUAGE plpgsql;

-- V16: audit trail also covers recording, review, dataset, script_proposal and app_user
-- (registration NFR: complete history of recordings, reviews and data changes).
-- fn_audit strips 'password_hash' from old/new JSON, so app_user can be audited safely.
CREATE TRIGGER trg_audit_recording
    AFTER INSERT OR UPDATE OR DELETE ON recording
    FOR EACH ROW EXECUTE FUNCTION fn_audit('recording', 'recording_id');

CREATE TRIGGER trg_audit_review
    AFTER INSERT OR UPDATE OR DELETE ON review
    FOR EACH ROW EXECUTE FUNCTION fn_audit('review', 'review_id');

CREATE TRIGGER trg_audit_dataset
    AFTER INSERT OR UPDATE OR DELETE ON dataset
    FOR EACH ROW EXECUTE FUNCTION fn_audit('dataset', 'dataset_id');

CREATE TRIGGER trg_audit_script_proposal
    AFTER INSERT OR UPDATE OR DELETE ON script_proposal
    FOR EACH ROW EXECUTE FUNCTION fn_audit('script_proposal', 'proposal_id');

CREATE TRIGGER trg_audit_app_user
    AFTER INSERT OR UPDATE OR DELETE ON app_user
    FOR EACH ROW EXECUTE FUNCTION fn_audit('app_user', 'user_id');

-- Example attachment — replicate this line for other tables:
CREATE TRIGGER trg_audit_script
    AFTER INSERT OR UPDATE OR DELETE ON script
    FOR EACH ROW EXECUTE FUNCTION fn_audit('script', 'script_id');

CREATE TRIGGER trg_audit_wave
    AFTER INSERT OR UPDATE OR DELETE ON wave
    FOR EACH ROW EXECUTE FUNCTION fn_audit('wave', 'wave_id');

CREATE TRIGGER trg_audit_task
    AFTER INSERT OR UPDATE OR DELETE ON task
    FOR EACH ROW EXECUTE FUNCTION fn_audit('task', 'task_id');

CREATE TRIGGER trg_audit_source_video
    AFTER INSERT OR UPDATE OR DELETE ON source_video
    FOR EACH ROW EXECUTE FUNCTION fn_audit('source_video', 'source_video_id');

CREATE TRIGGER trg_audit_free_batch
    AFTER INSERT OR UPDATE OR DELETE ON free_batch
    FOR EACH ROW EXECUTE FUNCTION fn_audit('free_batch', 'free_batch_id');

-- ============================================================
-- 6. ID GENERATION HELPERS (call from backend/API)
-- ============================================================

-- script_id = s_ + d1(en words) + d2(domain) + d3(relation) + 9-digit serial.
-- New IDs are 12 digits after s_; old 9-digit IDs remain valid.
-- Serial is sequential per counter, never random:
--   12 counters = en_word_count 1/2 x 3 seed domains x 2 relation codes
--   1 fallback counter for en_word_count > 2 and for domains added later
CREATE OR REPLACE FUNCTION fn_generate_script_id(
    p_en_word_count INT,            -- 1..9
    p_domain        TEXT,           -- domain.code, phải đang active
    p_relation_code INT             -- 1 = direct translation, 2 = proper noun
) RETURNS VARCHAR(16) AS $$
DECLARE
    v_domain_digit CHAR(1);
    v_serial       BIGINT;
BEGIN
    IF p_en_word_count NOT BETWEEN 1 AND 9 THEN
        RAISE EXCEPTION 'en_word_count must be 1..9 (single ID digit)';
    END IF;
    IF p_relation_code NOT IN (1, 2) THEN
        RAISE EXCEPTION 'relation_code must be 1 (direct translation) or 2 (proper noun)';
    END IF;

    SELECT id_digit INTO v_domain_digit
      FROM domain
     WHERE code = p_domain AND is_active;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'unknown or inactive script domain %', p_domain;
    END IF;

    IF p_en_word_count IN (1, 2) AND v_domain_digit IN ('1', '2', '3') THEN
        v_serial := nextval(format('script_serial_%s_%s_%s',
            p_en_word_count, v_domain_digit, p_relation_code)::regclass);
    ELSE
        v_serial := nextval('script_serial_other'::regclass);
    END IF;

    IF v_serial > 999999999 THEN
        RAISE EXCEPTION 'script serial counter exhausted 9 digits for en_word_count %', p_en_word_count;
    END IF;

    RETURN 's_'
        || p_en_word_count::text
        || v_domain_digit
        || p_relation_code::text
        || lpad(v_serial::text, 9, '0');
END $$ LANGUAGE plpgsql;

-- recording_id from script_id: r_cs_/r_vi_ + same 9 or 12 digits
-- (+ _u<speaker_id>) (+ _tN for take N>=2). Bỏ p_speaker_id thì giữ định dạng cũ,
-- để dữ liệu lịch sử vẫn đọc được.
CREATE OR REPLACE FUNCTION fn_generate_recording_id(
    p_script_id VARCHAR(16),
    p_variant   sentence_variant,
    p_take      INT DEFAULT 1,
    p_speaker_id BIGINT DEFAULT NULL
) RETURNS VARCHAR(64) AS $$ BEGIN
    IF p_script_id !~ '^s_([0-9]{9}|[0-9]{12})$' THEN
        RAISE EXCEPTION 'invalid script_id %', p_script_id;
    END IF;
    IF p_take < 1 THEN
        RAISE EXCEPTION 'take must be >= 1';
    END IF;
    RETURN 'r_'
        || (CASE p_variant WHEN 'code_switching'   THEN 'cs'
                           WHEN 'pure_vietnamese' THEN 'vi' END)
        || '_'
        || substr(p_script_id, 3)
        || (CASE WHEN p_speaker_id IS NOT NULL THEN '_u' || p_speaker_id::text ELSE '' END)
        || (CASE WHEN p_take > 1 THEN '_t' || p_take::text ELSE '' END);
END $$ LANGUAGE plpgsql;

-- ============================================================
-- 7. SEED DATA
-- ============================================================
-- Ba chủ đề gốc giữ nguyên code cũ để payload JSON hiện có vẫn hợp lệ.
INSERT INTO domain (code, name, id_digit) VALUES
    ('ItTechnology', 'Công nghệ thông tin', '1'),
    ('Education',    'Giáo dục',             '2'),
    ('DailyLife',    'Hội thoại hàng ngày',  '3');

INSERT INTO role (role_name, description) VALUES
    ('speaker',      'Records speech; reviews/flags text before recording'),
    ('reviewer',     'Reviews recordings and text quality'),
    ('task_manager', 'Creates, assigns, and monitors tasks'),
    ('admin',        'Manages data, users, configuration, and statistics');

INSERT INTO script_error_reason (reason_code, description, sort_order) VALUES
    ('meaningless',    'Câu không có nghĩa rõ ràng — nên bỏ và tìm câu khác', 10),
    ('unnatural',      'Chuyển ngữ Việt - Anh không tự nhiên — cần nói lại cho nghe như người bản xứ', 20),
    ('grammar',        'Lỗi ngữ pháp trong câu tiếng Anh hoặc tiếng Việt', 30),
    ('spelling',       'Lỗi chính tả trong câu tiếng Anh hoặc tiếng Việt', 40),
    ('mismatch',       'Hai câu không cùng nghĩa — phần tiếng Anh không dịch được sang tiếng Việt', 50),
    ('duplicate',      'Câu này đã có trong dữ liệu — không cần gửi lại', 60),
    ('other',          'Lỗi văn bản khác — ghi rõ ở ô bình luận', 99);

-- lý do từ chối bản ghi còn ĐÚNG 4 lý do — mỗi nhóm một mã.
-- Các mã cũ cùng nhóm (script_text_error, word_skipped_added, low_volume,
-- clipping_distortion, excess_silence) bị ẩn ở migrations/V10__four_rejection_reasons.sql.
INSERT INTO rejection_reason (reason_code, category, description) VALUES
    ('content_mismatch',    'content',        'Đọc thiếu / Sai văn bản — phần đọc không khớp với văn bản đã cho (thiếu từ, thêm từ hoặc sai nội dung)'),
    ('background_noise',    'audio_quality',  'Tạp âm / Tiếng ồn môi trường — nghe thấy tiếng khác lẫn vào bản ghi'),
    ('mispronunciation',    'pronunciation',  'Phát âm sai (Code-Switching) — đọc chưa đúng, cần tập lại rồi thu'),
    ('other',               'other',          'Lỗi khác — ghi rõ ở ô bình luận');

INSERT INTO system_config (config_key, config_value, value_type, description) VALUES
    ('system.contact_email',                 '',     'string', 'Contact email included in signed consent PDFs'),
    ('review.rounds_required',              '3',     'int',    'Independent reviews per recording'),
    ('review.default_blind',                'true',  'bool',   'Reviews are blind by default'),
    -- [TEAM_001] silence thresholds double as auto-QC limits: exceeding them fails QC at upload
    ('recording.max_leading_silence_sec',   '1',     'int',    'Max silence before speech: auto-QC threshold and speaker guidance'),
    ('recording.max_trailing_silence_sec',  '1',     'int',    'Max silence after speech: auto-QC threshold and speaker guidance'),
    -- [TEAM_001] analyser parameters (group proposal; DatabaseSeeder seeds the same keys for older DBs)
    ('recording.silence_noise_db',          '-35',   'int',    'dB threshold treated as silence by the auto-QC analyser'),
    ('recording.silence_min_duration_sec',  '0.5',   'string', 'Silences shorter than this (seconds) are ignored by the auto-QC analyser'),
    ('recording.audio_format_default',      'wav',   'string', 'Default audio format'),
    ('recording.max_take',                  '99',    'int',    'Highest re-record take number'),
    ('import.max_scripts_per_batch',        '100000','int',    'Sanity cap per import batch'),
    ('script.max_english_words',            '5',     'int',    'Maximum English words in each script pair'),
    ('recording.min_mean_volume_db',        '-50',   'string', 'Min mean volume (dBFS); below fails auto-QC as too_quiet'),
    ('recording.max_peak_db',               '-1',    'string', 'Max peak (dBFS); above fails auto-QC as clipping_detected'),
    -- anti-junk thresholds: PLACEHOLDER values, confirm with supervisor
    ('quality.speaker_min_approval_rate',        '60', 'int', 'Min approval rate (%) before a speaker is flagged'),
    ('quality.speaker_max_consecutive_qc_fail',  '5',  'int', 'Consecutive qc_failed recordings before warning/suspension'),
    ('quality.min_recordings_before_eval',       '20', 'int', 'Recordings needed before approval rate is evaluated'),
    -- hạn claim của hàng đợi. Người mở câu rồi bỏ ngang sẽ trả câu về
    -- hàng đợi sau tối đa số phút này, thay vì giữ mãi.
    ('queue.claim_ttl_minutes',                  '30',  'int', 'Minutes before an unclaimed queue item becomes claimable again'),
    -- lô câu văn bản Task Manager giao cho mỗi người duyệt (yêu cầu 2.2).
    ('text_review.batch_size',                   '100', 'int', 'Default number of pending sentences claimed per reviewer'),
    -- [V24] may duyet ban ghi, chi vao khi hai Reviewer nguoi lech nhau.
    ('ai_review.enabled',                'false', 'bool',   'Enable the AI recording reviewer. Needs ASR_ENDPOINT and ASR_MODEL set before turning on'),
    -- [V31] 0.0001 chu KHONG phai 0: AiReviewEvaluator so bang >=, nen dat 0 se lam
    -- 0 >= 0 dung va tu choi ca ban ghi doc khop hoan hao. Gia tri nay nam lot giua
    -- "khong sai tu nao" (WER = 0) va "sai it nhat mot tu" (WER = 1/so_tu).
    ('ai_review.wer_decision_threshold', '0.0001', 'string', 'Any word error rejects: 0 errors -> WER 0 -> approved, 1+ errors -> WER > 0 -> rejected'),
    -- [V26] tien trinh nen tu quet cac ban ghi dang hoa 1-1 roi goi may duyet.
    -- MAC DINH TAT co y: bat len tren mot ban trien khai dung ASR tu host la bat may chu
    -- tieu CPU deu dan cho nhan dang giong noi. May chu that bat tay ngay 17/11/2026,
    -- sau khi da chuyen sang dich vu nhan dang ben ngoai nen khong con ton CPU nua.
    ('ai_review.auto_enabled',           'false', 'bool',   'Background worker auto-reviews 1-1 ties. Turn on only after ASR is configured'),
    ('ai_review.auto_interval_seconds',  '60',    'string', 'Seconds between scans; each recording takes a few seconds on a hosted ASR'),
    ('ai_review.auto_batch_size',        '3',     'string', 'Max recordings per scan, processed serially so two transcriptions never overlap');

-- [V39] Bản cam kết v1.
--
-- BẮT BUỘC có ít nhất một dòng: user_consent.version trỏ vào bảng này, nên database rỗng
-- không có dòng nào thì KHÔNG AI đồng ý cam kết được, và người đọc mới không vào được.
--
-- ĐÂY LÀ BẢN NHÁP, CHƯA CÓ AI DUYỆT — dòng đầu của nội dung nói rõ điều đó. Thay bằng chữ
-- chính thức trước khi dùng thật: UPDATE nếu chưa ai đồng ý v1, còn đã có người đồng ý thì
-- phát hành v2 chứ không sửa v1.
INSERT INTO consent_document (version, title, body, effective_from, is_active) VALUES (
    'v1',
    '[BẢN NHÁP] Cam kết tham gia thu thập giọng nói — CodeSwitchLabel',
    $consent$[BẢN NHÁP — CHƯA ĐƯỢC DUYỆT. Thay bằng nội dung chính thức trước khi dùng thật.]

1. Việc tôi tham gia
Tôi tự nguyện đọc và thu âm các câu tiếng Việt và câu trộn Việt — Anh do hệ thống
CodeSwitchLabel cung cấp.

2. Dữ liệu được thu thập
- Bản ghi âm giọng nói của tôi.
- Thông tin hồ sơ người đọc: nhóm tuổi, giới tính, vùng miền giọng nói, nơi sinh.
Hệ thống KHÔNG thu thập nội dung nào khác ngoài phần tôi chủ động cung cấp.

3. Mục đích sử dụng
Dữ liệu dùng để xây dựng tập dữ liệu huấn luyện và đánh giá hệ nhận dạng tiếng nói
tiếng Việt có xen tiếng Anh, phục vụ nghiên cứu và học thuật.

4. Công bố
Tập dữ liệu có thể được công bố cho mục đích nghiên cứu. Khi công bố, bản ghi được
phát hành kèm thông tin hồ sơ ở dạng NHÓM (nhóm tuổi, giới tính, vùng miền), không
kèm họ tên, email hay số điện thoại của tôi.

5. Quyền của tôi
- Tôi được dừng tham gia bất cứ lúc nào, không cần nêu lý do.
- Tôi được yêu cầu gỡ bản ghi của mình khỏi tập dữ liệu chưa công bố.
- Với tập đã công bố, việc thu hồi có giới hạn về mặt kỹ thuật, và điều này được
  nói rõ với tôi trước khi tôi đồng ý.

6. Thời gian lưu trữ
[CẦN ĐIỀN: thời gian lưu dữ liệu và cách xử lý khi hết thời gian đó.]

7. Liên hệ
[CẦN ĐIỀN: tên và cách liên hệ của người chịu trách nhiệm dữ liệu.]

Tôi xác nhận đã đọc, hiểu và đồng ý với các nội dung trên.$consent$,
    CURRENT_DATE,
    TRUE
);

-- Bootstrap admin — KHÔNG lưu mã hash mật khẩu trong SQL seed.
-- DatabaseSeeder gán hash thật (từ Seed:DefaultPassword) khi ứng dụng khởi động,
-- nên không cần—and không nên—để hash cứng trong file lược đồ.
INSERT INTO app_user (role_id, full_name, email, password_hash, status)
SELECT role_id, 'System Admin', 'admin@codeswitchlabel.local',
       '', 'active'
FROM role WHERE role_name = 'admin';

-- [V24] Tai khoan nguoi duyet MAY. Phai co that vi review.reviewer_id la khoa
-- ngoai toi app_user(user_id), khong nhan gia tri ao.
--
-- password_hash la chuoi KHONG phai bcrypt hop le, nen khong mat khau nao dang
-- nhap duoc. An toan vi BcryptPasswordHasher.Verify bat loi parse va tra false.
-- DatabaseSeeder chi gan hash cho danh sach email co dinh cua no, khong co email nay.
INSERT INTO app_user (role_id, full_name, email, password_hash, status)
SELECT role_id, 'AI Reviewer', 'ai-reviewer@codeswitchlabel.local',
       '!ai-reviewer-no-login', 'active'
FROM role WHERE role_name = 'reviewer';

-- ============================================================
-- 8. DASHBOARD / STATISTICS VIEWS  (proposal §3.2c — Admin)
-- ============================================================

CREATE VIEW v_dashboard_summary AS
SELECT
    (SELECT COUNT(*) FROM wave)                                  AS total_waves,
    (SELECT COUNT(*) FROM wave WHERE status = 'open')             AS open_waves,
    (SELECT COUNT(*) FROM wave WHERE status = 'in_progress')     AS active_waves,
    (SELECT COUNT(*) FROM script)                                    AS total_scripts,
    (SELECT COUNT(*) FROM script WHERE status = 'validated')         AS validated_scripts,
    (SELECT COUNT(*) FROM script WHERE status = 'pending_validation') AS pending_scripts,
    (SELECT COUNT(*) FROM recording)                                 AS total_recordings,
    (SELECT COUNT(*) FROM recording WHERE status = 'approved')       AS approved_recordings,
    (SELECT COUNT(*) FROM recording WHERE status = 'rejected')       AS rejected_recordings,
    (SELECT COALESCE(SUM(duration_sec), 0) FROM recording
        WHERE status = 'approved')                                   AS approved_duration_sec,
    (SELECT COUNT(*) FROM speaker_profile)                           AS speakers,
    (SELECT COUNT(*) FROM app_user
        WHERE role_id = (SELECT role_id FROM role WHERE role_name = 'reviewer')) AS reviewers,
    (SELECT COUNT(*) FROM dataset WHERE status = 'released')         AS released_datasets;

CREATE VIEW v_speaker_performance AS
SELECT
    u.user_id,
    u.full_name,
    COUNT(r.recording_id)                                        AS recordings,
    COUNT(*) FILTER (WHERE r.status = 'approved')                AS approved,
    COUNT(*) FILTER (WHERE r.status = 'rejected')                AS rejected,
    ROUND(100.0 * COUNT(*) FILTER (WHERE r.status = 'approved')
          / NULLIF(COUNT(*) FILTER (WHERE r.status IN ('approved', 'rejected')), 0), 1)
                                                                 AS approval_rate_pct
FROM app_user u
JOIN recording r ON r.speaker_id = u.user_id
GROUP BY u.user_id, u.full_name;

CREATE VIEW v_rejection_reason_stats AS
SELECT
    rr.reason_code,
    rr.category,
    COUNT(*) AS times_used
FROM review_rejection_reason rrr
JOIN rejection_reason rr ON rr.reason_id = rrr.reason_id
GROUP BY rr.reason_code, rr.category;

CREATE VIEW v_reviewer_performance AS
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

CREATE VIEW v_task_progress AS
SELECT
    t.task_id,
    t.wave_id,
    c.wave_name,
    t.task_type,
    t.domain,
    t.status        AS task_status,
    t.target_qty,
    t.deadline,
    -- một task có thể giao cho nhiều người. Chỉ tiêu là của cả nhóm nên
    -- không nhân theo số này — chỉ để báo cáo biết đang chia việc cho bao nhiêu người.
    (SELECT COUNT(*) FROM task_assignment a
        WHERE a.task_id = t.task_id AND a.assignment_status IN ('active', 'completed')) AS assignee_count,
    (SELECT COUNT(*) FROM task_script ts WHERE ts.task_id = t.task_id) AS scripts_assigned,
    (SELECT COUNT(*) FROM task_script ts
        WHERE ts.task_id = t.task_id AND ts.status = 'completed')      AS scripts_completed,
    (SELECT COUNT(*) FROM review rv WHERE rv.task_id = t.task_id)      AS reviews_done
FROM task t
LEFT JOIN wave c ON c.wave_id = t.wave_id;

-- Wave-level planning/progress summary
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
GROUP BY
    c.wave_id,
    c.wave_name,
    c.domain,
    c.target_qty,
    c.status,
    c.assigned_to;

-- Release validation: scripts inside a dataset missing one of the r_cs / r_vi pair
CREATE VIEW v_dataset_missing_pair AS
SELECT
    dr.dataset_id,
    r.script_id,
    r.speaker_id,
    COUNT(*) FILTER (WHERE r.sentence_variant = 'code_switching')   AS has_cs,
    COUNT(*) FILTER (WHERE r.sentence_variant = 'pure_vietnamese') AS has_vi
FROM dataset_recording dr
JOIN recording r ON r.recording_id = dr.recording_id
GROUP BY dr.dataset_id, r.script_id, r.speaker_id
HAVING COUNT(*) FILTER (WHERE r.sentence_variant = 'code_switching') = 0
    OR COUNT(*) FILTER (WHERE r.sentence_variant = 'pure_vietnamese') = 0;

-- Trả bài thu âm bị từ chối về kho của đợt: tạo mục task_script cho người nhận khác
-- trong cùng đợt chưa thu cặp câu này. ON CONFLICT DO NOTHING an toàn dưới cạnh tranh.
CREATE OR REPLACE FUNCTION fn_backfill_recording_task_from_wave(p_task_id BIGINT, p_count INT)
RETURNS INT LANGUAGE plpgsql AS $$
DECLARE v_added INT := 0; v_wave BIGINT; v_domain TEXT; v_wave_only BOOLEAN;
BEGIN
  SELECT t.wave_id, t.domain, t.warehouse_wave_only
    INTO v_wave, v_domain, v_wave_only
    FROM task t
   WHERE t.task_id = p_task_id AND t.task_type = 'recording';
  IF NOT FOUND OR v_wave IS NULL OR p_count <= 0 THEN RETURN 0; END IF;

  INSERT INTO task_script (task_id, script_id, status, included_at, assignee_user_id)
  SELECT p_task_id, s.script_id, 'pending', now(), NULL
  FROM script s
  WHERE s.status = 'validated' AND s.domain = v_domain
    AND (s.wave_id = v_wave OR (NOT v_wave_only AND s.wave_id IS NULL AND s.contribution_task_id IS NULL))
    AND NOT EXISTS (
      SELECT 1 FROM task_script ts
      JOIN task t2 ON t2.task_id = ts.task_id
      WHERE ts.script_id = s.script_id
        AND t2.task_type = 'recording'
        AND t2.status <> 'cancelled'
        AND (ts.status IN ('pending', 'buffer', 'reported') OR (v_wave_only AND ts.status = 'skipped'))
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
  ORDER BY CASE WHEN s.wave_id = v_wave THEN 0 ELSE 1 END, s.created_at, s.script_id
  LIMIT p_count
  FOR UPDATE OF s SKIP LOCKED
  ON CONFLICT (task_id, script_id) WHERE assignee_user_id IS NULL DO NOTHING;

  GET DIAGNOSTICS v_added = ROW_COUNT;
  RETURN v_added;
END $$;

-- Promote one reserved task script when an active script is removed from the pool.
-- SKIP LOCKED keeps concurrent reports from promoting the same reserve row.
CREATE OR REPLACE FUNCTION fn_promote_task_script_buffer(p_task_id BIGINT, p_assignee_user_id BIGINT)
RETURNS BIGINT LANGUAGE plpgsql AS $$
DECLARE v_task_script_id BIGINT;
BEGIN
  UPDATE task_script
     SET status = 'pending', assignee_user_id = p_assignee_user_id
   WHERE task_script_id = (
       SELECT task_script_id
         FROM task_script
        WHERE task_id = p_task_id AND status = 'buffer'
        ORDER BY included_at, task_script_id
        FOR UPDATE SKIP LOCKED
        LIMIT 1
   )
  RETURNING task_script_id INTO v_task_script_id;
  RETURN v_task_script_id;
END $$;

COMMIT;

-- V74: LLM configuration
CREATE TABLE IF NOT EXISTS llm_config_state (
    singleton boolean PRIMARY KEY DEFAULT true CHECK (singleton),
    version bigint NOT NULL DEFAULT 0,
    activated_at timestamptz,
    updated_by bigint
);
INSERT INTO llm_config_state DEFAULT VALUES ON CONFLICT DO NOTHING;

CREATE TABLE IF NOT EXISTS llm_configs (
    id uuid PRIMARY KEY,
    name varchar(128) NOT NULL,
    provider varchar(64) NOT NULL,
    endpoint text NOT NULL,
    model varchar(256) NOT NULL,
    api_key_encrypted text,
    stage varchar(16) NOT NULL CHECK (stage IN ('initial','crossCheck')),
    priority integer NOT NULL CHECK (priority > 0),
    timeout_seconds integer NOT NULL CHECK (timeout_seconds BETWEEN 1 AND 600),
    is_enabled boolean NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    updated_by bigint NOT NULL,
    UNIQUE (stage, priority) DEFERRABLE INITIALLY DEFERRED
);

-- V75
ALTER TABLE task
    ADD COLUMN IF NOT EXISTS recording_until timestamptz,
    ADD COLUMN IF NOT EXISTS review_until timestamptz,
    ADD COLUMN IF NOT EXISTS retake_until timestamptz,
    ADD COLUMN IF NOT EXISTS final_review_until timestamptz;

CREATE TABLE IF NOT EXISTS llm_model_health (
    identity_hash text PRIMARY KEY,
    failed_at timestamptz NOT NULL,
    retry_at timestamptz,
    reason text NOT NULL
);

-- Each segment has only one next step. The row is removed once that step finishes.
CREATE TABLE IF NOT EXISTS llm_label_retry (
    source_segment_id bigint PRIMARY KEY REFERENCES source_segment(source_segment_id) ON DELETE CASCADE,
    stage text NOT NULL CHECK (stage IN ('initial','crossCheck')),
    input_hash text NOT NULL,
    next_attempt_at timestamptz NOT NULL,
    attempts integer NOT NULL DEFAULT 0,
    last_error text NOT NULL,
    lease_id uuid,
    lease_until timestamptz
);
CREATE INDEX IF NOT EXISTS ix_llm_label_retry_due ON llm_label_retry(next_attempt_at,source_segment_id);

-- V77
ALTER TABLE task
 ADD COLUMN parent_task_id bigint REFERENCES task(task_id) ON DELETE RESTRICT,
 ADD COLUMN child_kind text CHECK (child_kind IN ('Retake','Reserve','Supplement')),
 ADD COLUMN coordination_stage text CHECK (coordination_stage IN ('Recording','Contribution','Review','Retake','Reserve','Finished')),
 ADD COLUMN write_until timestamptz,
 ADD COLUMN reserve_until timestamptz,
 ADD COLUMN version bigint NOT NULL DEFAULT 0,
 ADD COLUMN coordinated_done integer,
 ADD COLUMN coordinated_submitted integer,
 ADD CONSTRAINT valid_child CHECK ((parent_task_id IS NULL) = (child_kind IS NULL) AND parent_task_id IS DISTINCT FROM task_id);
CREATE INDEX task_parent_idx ON task(parent_task_id) WHERE parent_task_id IS NOT NULL;
CREATE INDEX task_stage_idx ON task(coordination_stage,deadline) WHERE coordination_stage IS NOT NULL;
ALTER TABLE task_script ADD COLUMN root_task_script_id bigint REFERENCES task_script(task_script_id) ON DELETE RESTRICT;
CREATE INDEX task_script_root_idx ON task_script(root_task_script_id);
-- Buffer rows already reserve scripts in all warehouse selectors. Keep one source of truth.
CREATE VIEW task_reserve_script AS
 SELECT task_id, script_id, task_script_id, included_at FROM task_script WHERE status='buffer';
CREATE TABLE task_rework (
 id bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
 root_task_id bigint NOT NULL REFERENCES task(task_id),
 root_task_script_id bigint REFERENCES task_script(task_script_id),
 from_user_id bigint REFERENCES app_user(user_id),
 reason text NOT NULL, qty integer NOT NULL CHECK(qty>0),
 child_task_id bigint REFERENCES task(task_id),
 state text NOT NULL CHECK(state IN ('Waiting','Assigned','Resolved','Released')),
 created_at timestamptz NOT NULL, resolved_at timestamptz
);
CREATE UNIQUE INDEX task_rework_open ON task_rework(root_task_script_id) WHERE state IN ('Waiting','Assigned');
CREATE INDEX task_rework_root ON task_rework(root_task_id,state);
CREATE TABLE task_coordination_event (
 id bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
 task_id bigint NOT NULL REFERENCES task(task_id),
 actor_id bigint REFERENCES app_user(user_id), action text NOT NULL,
 request_id text NOT NULL, payload_hash text NOT NULL, result jsonb NOT NULL,
 created_at timestamptz NOT NULL, UNIQUE(task_id,action,request_id)
);
CREATE OR REPLACE VIEW v_wave_progress AS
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
LEFT JOIN task t ON t.wave_id = c.wave_id AND t.parent_task_id IS NULL
    AND NOT EXISTS (SELECT 1 FROM task child WHERE child.parent_task_id IS NOT NULL
        AND child.task_id = COALESCE(t.recording_task_id,t.contribution_task_id))
GROUP BY
    c.wave_id,
    c.wave_name,
    c.domain,
    c.target_qty,
    c.status,

    c.assigned_to;

-- V78
-- One pending proposal per script remains enforced by V9.
ALTER TABLE task ADD COLUMN report_root_task_id bigint UNIQUE REFERENCES task(task_id);
ALTER TABLE script_proposal ADD COLUMN assigned_reviewer_id bigint REFERENCES app_user(user_id);
CREATE TABLE script_report_occurrence (
    proposal_id bigint NOT NULL REFERENCES script_proposal(proposal_id) ON DELETE CASCADE,
    task_script_id bigint NOT NULL REFERENCES task_script(task_script_id) ON DELETE CASCADE,
    root_task_id bigint NOT NULL REFERENCES task(task_id),
    speaker_id bigint NOT NULL REFERENCES app_user(user_id),
    error_reason_id smallint NOT NULL REFERENCES script_error_reason(reason_id),
    comment text,
    created_at timestamptz NOT NULL,
    PRIMARY KEY (proposal_id, task_script_id)
);
CREATE INDEX ix_report_root ON script_report_occurrence(root_task_id, proposal_id);
CREATE INDEX ix_report_speaker ON script_report_occurrence(speaker_id, proposal_id);
INSERT INTO script_report_occurrence
SELECT p.proposal_id, s.task_script_id, coalesce(t.parent_task_id,t.task_id),
       p.proposer_id,p.error_reason_id,p.comment,p.created_at
FROM script_proposal p JOIN task_script s ON s.task_script_id=p.report_task_script_id
JOIN task t ON t.task_id=s.task_id
WHERE p.kind='report' AND p.error_reason_id IS NOT NULL;

-- Older consolidated installs omitted the segment reviewer fields from V49.
ALTER TABLE source_segment
    ADD COLUMN IF NOT EXISTS transcript_reviewed_by bigint REFERENCES app_user(user_id) ON DELETE SET NULL,
    ADD COLUMN IF NOT EXISTS labels_reviewed_by bigint REFERENCES app_user(user_id) ON DELETE SET NULL;

-- Rename in place: preserve identity sequence, foreign keys, payloads and job history.
ALTER TABLE script_import_job RENAME TO background_job;
COMMENT ON TABLE background_job IS 'CodeSwitchLabel baseline V82';
ALTER TABLE background_job
    ADD COLUMN kind text NOT NULL DEFAULT 'import' CHECK (kind IN ('import','dataset','corpus','report')),
    ADD COLUMN request jsonb,
    ADD COLUMN attempts integer NOT NULL DEFAULT 0 CHECK (attempts >= 0),
    ADD COLUMN available_at timestamptz NOT NULL DEFAULT now(),
    ADD COLUMN claim_id uuid,
    ADD CONSTRAINT job_payload CHECK (kind = 'import' OR request IS NOT NULL),
    ADD CONSTRAINT job_claim CHECK (kind = 'import' OR (status = 'Processing') = (claim_id IS NOT NULL));

-- Automatically updatable. Import recovery and payload cleanup must never see exports.
CREATE VIEW script_import_job AS
SELECT initial_wave_version, job_id, submitted_by, file_name, file_key, batch_name,
       domain, wave_id, buffer_qty, status, total, processed, result_json, error, created_at, updated_at,
       attempts, available_at, claim_id
FROM background_job WHERE kind = 'import' WITH CASCADED CHECK OPTION;

CREATE INDEX background_job_ready ON background_job(kind, available_at, job_id)
    WHERE status = 'Queued';
CREATE INDEX background_job_running ON background_job(kind) WHERE status = 'Processing';
CREATE INDEX background_job_history ON background_job(submitted_by, kind, job_id DESC);
CREATE INDEX task_video_review_queue ON task_video(reviewer_user_id, labels_reviewer_user_id, task_id, source_video_id)
    WHERE status IN ('queued','in_review');
CREATE INDEX task_script_progress ON task_script(task_id, assignee_user_id, script_id) INCLUDE (status);
CREATE INDEX recording_speaker_history ON recording(speaker_id, recorded_at DESC, recording_id);
CREATE INDEX recording_approved_pairs ON recording(speaker_id, script_id, sentence_variant)
    INCLUDE (recording_id) WHERE status = 'approved';
CREATE INDEX recording_latest_variant ON recording(speaker_id, script_id, sentence_variant, recorded_at DESC, recording_id DESC)
    INCLUDE (status, duration_sec);

-- Derived only. The original recordings, decisions and release snapshots remain authoritative.
CREATE VIEW recording_pair_source AS
SELECT speaker_id, script_id, max(recorded_at) AS last_at, sum(duration_sec) AS duration,
       max(recording_id) FILTER (WHERE sentence_variant = 'code_switching') AS cs_id,
       max(recording_id) FILTER (WHERE sentence_variant = 'pure_vietnamese') AS vi_id,
       max(status::text) FILTER (WHERE sentence_variant = 'code_switching') AS cs_status,
       max(status::text) FILTER (WHERE sentence_variant = 'pure_vietnamese') AS vi_status
FROM (
    SELECT DISTINCT ON (speaker_id, script_id, sentence_variant)
           speaker_id, script_id, sentence_variant, recorded_at, recording_id, status, duration_sec
    FROM recording
    ORDER BY speaker_id, script_id, sentence_variant, recorded_at DESC, recording_id DESC
) latest GROUP BY speaker_id, script_id;

CREATE TABLE recording_pair_index AS SELECT * FROM recording_pair_source;
ALTER TABLE recording_pair_index
    ADD PRIMARY KEY (speaker_id, script_id),
    ALTER COLUMN last_at SET NOT NULL,
    ALTER COLUMN duration SET NOT NULL,
    ADD CHECK (cs_id IS NOT NULL OR vi_id IS NOT NULL);
CREATE INDEX recording_pair_recent ON recording_pair_index(last_at DESC, script_id, speaker_id);
CREATE INDEX recording_pair_script ON recording_pair_index(script_id, speaker_id);
ANALYZE recording_pair_index;

CREATE FUNCTION refresh_recording_pair(who bigint, item varchar) RETURNS void
LANGUAGE plpgsql AS $$
BEGIN
    -- Serialize changes to different variants of the same pair, including the first insert.
    PERFORM pg_advisory_xact_lock(431511, hashtext(who::text || '/' || item));
    INSERT INTO recording_pair_index
    SELECT * FROM recording_pair_source WHERE speaker_id = who AND script_id = item
    ON CONFLICT (speaker_id,script_id) DO UPDATE SET
        last_at = excluded.last_at, duration = excluded.duration,
        cs_id = excluded.cs_id, vi_id = excluded.vi_id,
        cs_status = excluded.cs_status, vi_status = excluded.vi_status;
    IF NOT FOUND THEN
        DELETE FROM recording_pair_index WHERE speaker_id = who AND script_id = item;
    END IF;
END $$;

CREATE FUNCTION sync_recording_pair() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'TRUNCATE' THEN
        TRUNCATE recording_pair_index;
        RETURN NULL;
    END IF;
    IF TG_OP = 'DELETE' OR (TG_OP = 'UPDATE' AND
        (OLD.speaker_id,OLD.script_id) IS DISTINCT FROM (NEW.speaker_id,NEW.script_id)) THEN
        PERFORM refresh_recording_pair(OLD.speaker_id,OLD.script_id);
    END IF;
    IF TG_OP <> 'DELETE' THEN
        PERFORM refresh_recording_pair(NEW.speaker_id,NEW.script_id);
    END IF;
    RETURN NULL;
END $$;

CREATE TRIGGER recording_pair_changes AFTER INSERT OR DELETE OR UPDATE OF
    recording_id, speaker_id, script_id, sentence_variant, status, duration_sec, recorded_at
ON recording FOR EACH ROW EXECUTE FUNCTION sync_recording_pair();
CREATE TRIGGER recording_pair_reset AFTER TRUNCATE ON recording
FOR EACH STATEMENT EXECUTE FUNCTION sync_recording_pair();

-- Resolve legacy pending takes using the current review threshold at read time.
CREATE FUNCTION effective_take_status(take_id varchar, stored text, rounds integer)
RETURNS text LANGUAGE sql STABLE STRICT PARALLEL SAFE COST 5 AS $$
    SELECT CASE WHEN stored <> 'pending_review' THEN stored ELSE (
        SELECT CASE WHEN count(*) FILTER (WHERE decision='approved') > rounds / 2 THEN 'approved'
                    WHEN count(*) FILTER (WHERE decision='rejected') > rounds / 2 OR count(*) >= rounds THEN 'rejected'
                    ELSE 'pending_review' END FROM review WHERE recording_id = take_id
    ) END
$$;
COMMENT ON TABLE background_job IS 'CodeSwitchLabel baseline V83';

-- Keep the .NET ordinal comparison semantics, including untagged legacy scripts.
-- NULL marks a key that must be computed before accepting a negative result.
CREATE TABLE script_lookup (
    script_id varchar(16) PRIMARY KEY REFERENCES script(script_id) ON DELETE CASCADE ON UPDATE CASCADE,
    comparison_key text COLLATE "C"
);
INSERT INTO script_lookup(script_id) SELECT script_id FROM script;
CREATE INDEX script_lookup_value ON script_lookup USING hash(comparison_key);
CREATE INDEX script_lookup_pending ON script_lookup(script_id) WHERE comparison_key IS NULL;

CREATE FUNCTION invalidate_script_lookup() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'INSERT' OR NEW.cs_content IS DISTINCT FROM OLD.cs_content THEN
        INSERT INTO script_lookup(script_id) VALUES (NEW.script_id)
        ON CONFLICT (script_id) DO UPDATE SET comparison_key = NULL;
    END IF;
    RETURN NEW;
END $$;
CREATE TRIGGER script_lookup_changed AFTER INSERT OR UPDATE OF cs_content ON script
    FOR EACH ROW EXECUTE FUNCTION invalidate_script_lookup();
ANALYZE script_lookup;

-- The pool allocator locks the first eligible scripts in this order.
CREATE INDEX script_domain_available ON script(domain,created_at,script_id)
    WHERE status='validated' AND wave_id IS NULL AND contribution_task_id IS NULL;
COMMENT ON TABLE background_job IS 'CodeSwitchLabel baseline V84';

-- Match the expression used for case-insensitive login without changing legacy uniqueness rules.
CREATE INDEX app_user_email_lookup ON app_user (lower(email));
ANALYZE app_user;
-- The active-only uniqueness index cannot cover history or NOT IN status predicates.
CREATE INDEX task_assignment_lookup ON task_assignment (task_id, assignment_status)
    INCLUDE (user_id, target_qty);
ANALYZE task_assignment;
COMMENT ON TABLE background_job IS 'CodeSwitchLabel baseline V85';

CREATE TABLE llm_key_daily_usage (
    key_hash text NOT NULL,
    usage_day date NOT NULL,
    requests bigint NOT NULL,
    tokens bigint NOT NULL,
    missing_tokens bigint NOT NULL,
    PRIMARY KEY (key_hash, usage_day)
);
COMMENT ON TABLE background_job IS 'CodeSwitchLabel baseline V86';

ALTER TABLE source_segment ADD COLUMN label_models text[];
COMMENT ON TABLE background_job IS 'CodeSwitchLabel baseline V92';

CREATE TABLE review_pair_slot (
    task_id BIGINT NOT NULL REFERENCES task(task_id) ON DELETE CASCADE,
    reviewer_id BIGINT NOT NULL REFERENCES app_user(user_id) ON DELETE CASCADE,
    speaker_id BIGINT NOT NULL REFERENCES app_user(user_id) ON DELETE CASCADE,
    script_id VARCHAR(16) NOT NULL REFERENCES script(script_id) ON DELETE CASCADE,
    PRIMARY KEY (task_id, reviewer_id, speaker_id, script_id)
);
CREATE INDEX idx_review_pair_slot_pair ON review_pair_slot(task_id, speaker_id, script_id);
COMMENT ON TABLE background_job IS 'CodeSwitchLabel baseline V93';
