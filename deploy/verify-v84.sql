-- Run after V84 while writers are stopped. Normalized keys are populated at API startup.
DO $$
BEGIN
    IF EXISTS (
        SELECT 1 FROM script s FULL JOIN script_lookup k USING (script_id)
        WHERE s.script_id IS NULL OR k.script_id IS NULL
    ) THEN
        RAISE EXCEPTION 'V84 script lookup coverage mismatch';
    END IF;
    IF NOT EXISTS (
        SELECT FROM pg_trigger WHERE tgrelid = 'script'::regclass
          AND tgname = 'script_lookup_changed' AND tgenabled IN ('O', 'A')
    ) THEN
        RAISE EXCEPTION 'V84 script lookup trigger missing or disabled';
    END IF;
END $$;
