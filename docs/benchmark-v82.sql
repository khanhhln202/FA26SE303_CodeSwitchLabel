-- Synthetic data ONLY. Run on a disposable PostgreSQL cluster named csl_benchmark.
\set ON_ERROR_STOP on
DO $$ BEGIN
 IF current_database() <> 'csl_benchmark' OR EXISTS (SELECT FROM recording)
    OR EXISTS (SELECT FROM script) THEN RAISE EXCEPTION 'Expected empty benchmark database'; END IF;
END $$;
INSERT INTO app_user (role_id,full_name,email,password_hash)
SELECT (SELECT role_id FROM role WHERE role_name='speaker'), 'Benchmark '||n,
       'bench'||n||'@example.invalid','disabled' FROM generate_series(1,500) n ON CONFLICT DO NOTHING;
INSERT INTO script (script_id,cs_content,vi_content,domain,created_by)
SELECT 's_'||'011'||lpad(n::text,6,'0'),'test '||n,'test '||n,'ItTechnology',1 FROM generate_series(1,100000) n;
-- Five speakers per script. Commit in batches to bound deferred trigger memory.
DO $$
BEGIN
 FOR batch IN 0..99 LOOP
 INSERT INTO recording(recording_id,script_id,speaker_id,sentence_variant,cloud_link,duration_sec,status,recorded_at)
 SELECT 'r_'||v||'_'||'011'||lpad(n::text,6,'0')||'_u'||u, 's_'||'011'||lpad(n::text,6,'0'), u,
        (CASE v WHEN 'cs' THEN 'code_switching' ELSE 'pure_vietnamese' END)::sentence_variant,
        'synthetic/'||u||'/'||n||v,3,'approved',now()-n*interval '1 second'
 FROM generate_series(batch*1000+1,batch*1000+1000) n
 CROSS JOIN generate_series(0,4) k CROSS JOIN unnest(ARRAY['cs','vi']) v
 CROSS JOIN LATERAL (SELECT 3+((n*5+k)%500) AS u) s;
 COMMIT;
 END LOOP;
END $$;
ANALYZE;
