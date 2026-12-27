-- Run with psql -XqAt -v ON_ERROR_STOP=1 before and after V82 while all writers are stopped.
-- Compare logical V81 rows, including partitions through their parents, without exposing payloads.
BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET LOCAL timezone = 'UTC';
SET LOCAL datestyle = 'ISO, YMD';
SELECT format(
  'SELECT %L, count(*), coalesce(sum(hashtextextended((to_jsonb(t) - %s)::text, 0)),0), coalesce(sum(hashtextextended((to_jsonb(t) - %s)::text, 1)),0) FROM public.%I t',
  relname, omitted, omitted, relname)
FROM pg_class
CROSS JOIN LATERAL (SELECT CASE relname
  WHEN 'script_import_job' THEN 'ARRAY[''claim_id'',''attempts'',''available_at'']::text[]'
  WHEN 'source_segment' THEN 'array_remove(ARRAY[CASE WHEN to_jsonb(t)->>''labels_reviewed_by'' IS NULL THEN ''labels_reviewed_by'' END, CASE WHEN to_jsonb(t)->>''transcript_reviewed_by'' IS NULL THEN ''transcript_reviewed_by'' END],NULL)'
  ELSE 'ARRAY[]::text[]' END AS omitted) fields
WHERE relnamespace = 'public'::regnamespace AND NOT relispartition
  AND ((relkind IN ('r','p') AND relname NOT IN ('background_job','schema_migration','recording_pair_index','script_lookup'))
    OR (relkind = 'v' AND relname = 'script_import_job'))
ORDER BY relname
\gexec
SELECT 'invalid index', indexrelid::regclass FROM pg_index
WHERE NOT indisvalid AND indrelid IN (SELECT oid FROM pg_class WHERE relnamespace='public'::regnamespace);
SELECT 'unvalidated', conrelid::regclass, conname FROM pg_constraint
WHERE connamespace='public'::regnamespace AND NOT convalidated ORDER BY 2,3;
COMMIT;
