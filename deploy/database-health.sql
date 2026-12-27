-- PostgreSQL 16. Read-only diagnostic queries for a single database.
-- Run as the deployment role. Do not reset shared statistics between samples.
BEGIN READ ONLY;
SET LOCAL statement_timeout = '30s';

-- Activity and churn. Interpret counters relative to the statistics reset time.
SELECT datname, stats_reset, numbackends, deadlocks, temp_bytes, xact_rollback
FROM pg_stat_database WHERE datname=current_database();
SELECT relname, pg_size_pretty(pg_total_relation_size(relid)) AS size,
       n_live_tup, n_dead_tup, seq_scan, idx_scan, last_autoanalyze, last_autovacuum
FROM pg_stat_user_tables WHERE schemaname='public'
ORDER BY pg_total_relation_size(relid) DESC;
SELECT relname, indexrelname, pg_size_pretty(pg_relation_size(indexrelid)) AS size, idx_scan
FROM pg_stat_user_indexes WHERE schemaname='public'
ORDER BY pg_relation_size(indexrelid) DESC;

-- Candidate foreign key lookups. A partial index may already serve the application.
-- Confirm with an actual plan before adding write overhead.
SELECT c.conrelid::regclass AS child, c.conname, pg_get_constraintdef(c.oid) AS definition,
       pg_size_pretty(pg_table_size(c.conrelid)) AS child_size
FROM pg_constraint c
WHERE c.contype='f' AND c.conparentid=0 AND c.connamespace='public'::regnamespace
  AND NOT EXISTS (
    SELECT FROM pg_index i JOIN pg_class k ON k.oid=i.indexrelid
    JOIN pg_am am ON am.oid=k.relam
    WHERE i.indrelid=c.conrelid AND i.indisvalid AND i.indpred IS NULL
      AND am.amname='btree' AND i.indnkeyatts>=cardinality(c.conkey)
      AND i.indkey[0:cardinality(c.conkey)-1] @> c.conkey
  )
ORDER BY pg_table_size(c.conrelid) DESC, c.conname;

-- Report public write permissions without printing account details or credentials.
SELECT table_name, privilege_type FROM information_schema.table_privileges
WHERE table_schema='public' AND grantee='PUBLIC' AND privilege_type IN ('INSERT','UPDATE','DELETE','TRUNCATE');
SELECT state, wait_event_type, wait_event, count(*) AS sessions,
       max(clock_timestamp()-xact_start) AS longest_transaction
FROM pg_stat_activity WHERE datname=current_database()
GROUP BY state,wait_event_type,wait_event;
SELECT kind,status,count(*) AS jobs,min(created_at) AS oldest,max(attempts) AS max_attempts
FROM background_job WHERE status IN ('Queued','Processing','Failed')
GROUP BY kind,status ORDER BY kind,status;
COMMIT;
