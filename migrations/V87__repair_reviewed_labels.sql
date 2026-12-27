-- One-time correction of the reviewed snapshot. The first ID digit encodes
-- the English word count. Keep the original review and all linked work items.
DO $repair$
DECLARE
    fingerprint text;
    repaired int;
BEGIN
    PERFORM 1 FROM script
    WHERE script_id BETWEEN 's_131000000002' AND 's_131000000041'
       OR script_id IN ('s_211000000003', 's_231000000002')
    ORDER BY script_id FOR UPDATE;

    SELECT encode(sha256(convert_to(string_agg(script_id || '|' || cs_content || '|' || vi_content,
        E'\n' ORDER BY script_id COLLATE "C"), 'UTF8')), 'hex')
    INTO fingerprint FROM script
    WHERE script_id BETWEEN 's_131000000002' AND 's_131000000041'
       OR script_id IN ('s_211000000003', 's_231000000002');

    -- IDs may be reused on unrelated installations. Do not touch those.
    IF fingerprint IS DISTINCT FROM 'e652cd0c30315c71cfbbe4a34aa2ece29b2a92feceed1aadee67ad28ddd15e1f' THEN
        RETURN;
    END IF;

    CREATE TEMP TABLE label_fix_87 ON COMMIT DROP AS
    SELECT s.script_id AS old_id, fn_generate_script_id(3 - s.en_word_count, s.domain, 1) AS new_id,
        CASE WHEN s.cs_content LIKE '% track [en]package%' THEN 'track'
             WHEN s.cs_content LIKE '% unboxing [en]package%' THEN 'unboxing' END AS added
    FROM script s
    WHERE (s.script_id BETWEEN 's_131000000002' AND 's_131000000041'
        OR s.script_id IN ('s_211000000003', 's_231000000002'))
      AND s.status = 'validated'
      AND EXISTS (SELECT FROM script_review r WHERE r.script_id=s.script_id AND r.action='accepted')
      AND NOT EXISTS (SELECT FROM recording r WHERE r.script_id=s.script_id)
    ORDER BY s.script_id;

    IF (SELECT count(*) FROM label_fix_87) <> 42 THEN
        RAISE EXCEPTION 'Expected exactly 42 accepted scripts without recordings';
    END IF;

    -- Imported records may have serials ahead of the DB sequences.
    LOOP
        UPDATE label_fix_87 f SET new_id=fn_generate_script_id(3-s.en_word_count,s.domain,1)
        FROM script s WHERE s.script_id=f.old_id
          AND EXISTS (SELECT FROM script used WHERE used.script_id=f.new_id);
        EXIT WHEN NOT FOUND;
    END LOOP;

    DELETE FROM script_word w USING label_fix_87 f
    WHERE w.script_id=f.old_id AND f.added IS NULL AND w.en_word IN ('không','kẹt');
    GET DIAGNOSTICS repaired = ROW_COUNT;
    IF repaired <> 2 THEN RAISE EXCEPTION 'Expected two Vietnamese words'; END IF;

    -- One statement keeps immediate foreign keys valid. script_lookup cascades.
    WITH moved AS (
        UPDATE script s SET script_id=f.new_id, en_word_count=3-s.en_word_count
        FROM label_fix_87 f WHERE s.script_id=f.old_id
        RETURNING f.old_id, f.new_id, f.added
    ), reviews AS (
        UPDATE script_review r SET script_id=m.new_id FROM moved m WHERE r.script_id=m.old_id
    ), queue AS (
        UPDATE script_queue q SET script_id=m.new_id FROM moved m WHERE q.script_id=m.old_id
    ), proposals AS (
        UPDATE script_proposal p SET script_id=m.new_id FROM moved m WHERE p.script_id=m.old_id
    ), tasks AS (
        UPDATE task_script t SET script_id=m.new_id FROM moved m WHERE t.script_id=m.old_id
    ), batches AS (
        UPDATE free_batch_script b SET script_id=m.new_id FROM moved m WHERE b.script_id=m.old_id
    )
    UPDATE script_word w SET script_id=m.new_id, word_position=CASE WHEN m.added IS NULL THEN 1 ELSE 2 END
    FROM moved m WHERE w.script_id=m.old_id
      AND w.en_word=CASE WHEN m.added IS NOT NULL THEN 'package'
                         WHEN m.old_id='s_211000000003' THEN 'laptop' ELSE 'traffic' END;
    GET DIAGNOSTICS repaired = ROW_COUNT;
    IF repaired <> 42 THEN RAISE EXCEPTION 'Unexpected word alignment'; END IF;

    INSERT INTO script_word(script_id,word_position,en_word,vi_word)
    SELECT new_id,1,added,CASE added WHEN 'track' THEN 'theo dõi' ELSE 'mở hộp' END
    FROM label_fix_87 WHERE added IS NOT NULL;

    UPDATE script s SET cs_content = CASE WHEN f.added IS NOT NULL THEN
        replace(cs_content, f.added || ' [en]package', '[en]' || f.added || ' package')
        ELSE replace(replace(cs_content, '[en]không [vi]', 'không '), '[en]kẹt [vi]', 'kẹt ') END
    FROM label_fix_87 f WHERE s.script_id=f.new_id;
    GET DIAGNOSTICS repaired = ROW_COUNT;
    IF repaired <> 42 THEN RAISE EXCEPTION 'Incomplete label correction'; END IF;
END
$repair$;
