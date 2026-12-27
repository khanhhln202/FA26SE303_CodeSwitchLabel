# CodeSwitchLabel database V82 through V85

## Data map

Apply [V82](../migrations/V82__background_jobs_and_interactive_indexes.sql), [V83](../migrations/V83__recording_pair_index.sql), [V84](../migrations/V84__script_lookup.sql) and [V85](../migrations/V85__interactive_lookups.sql) in order to upgrade PostgreSQL 16 from V81. Existing domain records stay in place. New installations use the [consolidated schema](FA26SE303_CodeSwitchLabel.sql) once.

See [interactive API load results](interactive-api-load.md) for the 500-user test scope, failures and release criteria.

| Existing records | Destination and validation |
| --- | --- |
| Roles, accounts, profiles, domains, memberships, consents, documents, signatures, settings and audit partitions | Same tables and keys. Check historical consent versions, signatures, access by role and partition routing. |
| Scripts, words, reviews, batches, proposals, errors and report occurrences | Same rows, ordering, parent IDs and text. Verify both languages and reviewer decisions. |
| Script imports | Rename the table in place to `background_job`. All old fields stay intact. Existing jobs have kind `import` and retain their identity sequence. An updatable view filters import queries and cleanup. |
| Waves, registrations, task assignments, task scripts, free batches, queue entries, coordination and rework | Same keys and eligibility rules. Compare progress by task and speaker. A completed unassigned legacy item counts once per approved speaker. |
| Recordings, task links, reviews, AI results, reasons and reason links | Preserve takes, judgments and storage references. Check that approved variants belong to the same script and speaker. |
| Videos, segments, task videos, learned words, model settings, health and retries | Preserve assignment and timing. Add missing segment reviewer references as nullable fields. Never infer unknown historical reviewers. An existing claim takes precedence over unclaimed work. |
| Datasets, membership and release snapshots | Same IDs and snapshot JSON. Compare archive entries and audio keys against the release snapshot even when live metadata has changed. |

## Recording pair index

V83 calculates the two latest takes for each speaker and script. The primary key of `recording_pair_index` is (speaker_id, script_id). PostgreSQL triggers refresh the affected key in the same transaction as each write. Different variants share an advisory lock for that key. An update that changes the speaker or script refreshes both keys. The underlying recordings and reviews remain authoritative. Pending decisions still use live votes and the current review threshold.

[verify-v83.sql](../deploy/verify-v83.sql) compares every stored pair against a fresh calculation. Run it after migrations and bulk restores. Rebuilding the index requires a maintenance window. With writers stopped, use one transaction to truncate only recording_pair_index and refill it from recording_pair_source, then verify before reopening. Never truncate recording to rebuild an index.

On the synthetic million-row fixture, an EXPLAIN ANALYZE for the latest 20 admin pairs went from 7,753 ms when regrouping the recording table to 0.407 ms for the indexed page lookup. These individual plans exclude total counts, detailed rows, file signing and HTTP work. The additional table and index maintenance increase write cost.

## Jobs and clients

Admin requests use `POST /api/admin/jobs`. Send `{"kind":"dataset","recordingIds":["r_cs_211000001_u101","r_vi_211000001_u101"]}`, `{"kind":"corpus"}` or `{"kind":"report"}`. Dataset requests require 1–1,000 recording IDs. Selection IDs are fixed at submission. Eligibility and corpus contents are evaluated at execution. A report counts recordings by status and variant at execution time.

A successful submission returns HTTP 202 with an ID. Repeat submissions for the same pending selection return the pending ID. Poll `GET /api/admin/jobs?kind=dataset` for the current admin's latest 20 jobs of that kind. During generation progress is 0/2, during upload it is 1/2 and after publication it is 2/2. On completion, request `GET /api/admin/jobs/{id}/download`. Imports keep their existing endpoints. Direct ZIP endpoints remain available to existing clients.

Workers use independent PostgreSQL advisory locks for imports, selected recordings, corpus and CSV reports. Each kind runs one job at a time across replicas. Imports poll every second and exports every three seconds. A separate slot prevents a large corpus from blocking imports. Use session-capable PostgreSQL connections. Transaction pooling cannot hold the export lock across file operations.

A lost session releases its slot. A replacement worker recovers only that kind and changes its claim ID. Stale workers cannot finalize a newer claim. After three interrupted attempts a job fails. Temporary failures use bounded retries. Inspect failed jobs and storage availability before resubmitting. Results live under `job-results/`. No automatic expiry is configured. Monitor storage usage and reconcile unreferenced objects before any cleanup.

## Interactive reads

The admin recording list requests one page and loads speaker and topic options separately. Filters apply before pagination. Selection keeps raw IDs across pages. The dashboard uses a grouped summary without loading audio links. Each pair uses the latest take per variant ordered by recording time and ID. A rejected take wins over a QC failure, then both approved variants are required for approval. Tests compare filtered counts to the domain rules.

The application defaults to 32 pooled connections per process unless the connection string sets a maximum or a larger minimum. Size explicit limits across all replicas so the sum of application pools, worker connections, maintenance clients and reserved slots fits PostgreSQL's connection budget.

### Simultaneous reads

[InteractiveReads](../backend/src/CodeSwitchLabel.Repositories/Repositories/InteractiveReads.cs) combines up to 32 concurrent account lookups or default-order speaker recording pages per database operation. An idle reader starts immediately. Overlapping callers wait for a full batch or a short timer. The actual delay depends on host scheduling. Each batch starts a new database snapshot. No prior account result is cached.

The caller's speaker ID, page offset and limit stay together in PostgreSQL. Results return by request position. An owner mismatch fails the batch. A cancelled HTTP request stops waiting without cancelling unrelated requests. SQL reads have a 30-second deadline. Filtered searches, other sorts and active transactions retain the normal repository queries. Pooled EF contexts clear their audit identity on synchronous and asynchronous disposal.

## Script duplicate checks in V84

A separate script_lookup row holds the comparison key for each script. Inserts and content edits invalidate the key in the same transaction. Deleting a script also removes its key. The API fills pending keys in pages of 4,096 during startup. Grant the application role SELECT, INSERT and UPDATE on script_lookup. Allow time for the first startup and check the remaining count with `SELECT count(*) FROM script_lookup WHERE comparison_key IS NULL`. New writes can leave pending keys until the next duplicate check. Each check includes pending scripts and normalizes their current text with the same .NET function as the backfill. A version check prevents a concurrent edit from receiving a stale key.

Keep the lookup trigger enabled when loading data. After a restore verify coverage before startup. If the normalization algorithm changes, invalidate all keys during the maintenance window and run the API backfill again. The lookup accelerates existing duplicate checks. It does not introduce a new uniqueness constraint on normalized legacy text.

API connections now prepare up to 64 repeatedly executed statements per connection. Use `Max Auto Prepare=0` for deployments that cannot use prepared statements. File downloads retain their concurrency limit. New export requests are limited to 30 submissions per authenticated administrator per minute per API process.

## Maintenance window

1. Rehearse on a restored copy with the same PostgreSQL major version, storage layout and grants. Verify the installed version, migration checksums, role permissions, available disk, backup time and restore time. Treat a missing ledger as unknown unless the schema has the current baseline marker. Reconcile any historical checksum differences with the recorded release SQL.
2. Close public traffic, let active jobs finish, stop all API replicas and other writers. Preserve the previous deployment images and configuration. Take a custom-format backup with `pg_dump -Fc` and a matching object storage inventory and backup. Verify the dump with a trial restore into a separate database. Keep secrets outside source control.
3. From the repo root run `psql -XqAtv ON_ERROR_STOP=1 -f deploy/verify-v82.sql > before.txt` against the stopped V81 database using standard PostgreSQL connection settings. Record sequence values, role grants and missing media separately.
4. Apply V82, V83, V84 and V85 in order using the versioned migration runner in [deploy.sh](../deploy/deploy.sh). It records the checksum with the migration and compares manifests at V82 and verifies all derived pairs at V83 before restarting workers. Keep traffic closed. For a disposable rehearsal without a ledger, use `psql -X -1 -v ON_ERROR_STOP=1 -f migrations/V82__background_jobs_and_interactive_indexes.sql`. Then repeat with migrations/V83__recording_pair_index.sql and run deploy/verify-v83.sql. Apply migrations/V84__script_lookup.sql and run deploy/verify-v84.sql. For that rehearsal run the verification query again as `after.txt` before any worker or startup writes. Verify the files match. The two checksums per table help detect changes but do not verify storage objects. Compare media keys against the inventory. Verify the application role can read and write the new view and underlying job table and use the existing identity sequence.
5. Confirm no unexpected invalid indexes or unvalidated constraints. Smoke-test login, consent, claim/resume, recording, review, import, job status and download with the matching application versions. Verify another user cannot retrieve those results. Reopen traffic only after reconciliation and smoke tests succeed.
6. On failure before reopening, keep writers stopped. Restore the backup into a separate empty database with `pg_restore --exit-on-error`, compare it against the original manifest, restore matching application versions and switch the connection back. Preserve the failed database for diagnosis. After reopening, capture and reconcile subsequent writes before any restore.

## Operational checks

Run [database-health.sql](../deploy/database-health.sql) on the target database with psql before release and after a representative traffic window. The job query requires V82 or newer. Compare the statistics reset timestamps. Check table growth, dead rows, slow maintenance, index scans, public write grants, blocked sessions and queued work. The foreign key query lists candidates for investigation. A partially indexed queue or a small lookup table may have no need for another index.

In an isolated PostgreSQL 16 rehearsal the migration manifest covered 46 logical tables including the audit parent. The restored backup and upgrade retained the original manifest, including pending and finished import jobs. Fresh and upgraded schema dumps differed only in how PostgreSQL printed four equivalent array casts in check constraints. Two concurrent updates to different variants of one pair retained both changes. No real media objects were used in this rehearsal.

## Performance and regression checks

Run `dotnet test backend/CodeSwitchLabel.sln` with Docker running. Build the UI with `npm run build` in FRONTEND. Test selecting recording pairs, refreshing the page while the job runs, viewing an error, and downloading after navigation.

The explicit RecordingLoadTests class uses an isolated Testcontainer and the in-process API with test storage. Run the built test executable with `-explicit only -class CodeSwitchLabel.Tests.Integration.RecordingLoadTests -showLiveOutput`. It creates 500 speakers, 100,000 scripts and one million recordings. It measures a burst of recording searches before and during a report. It also reports separately paced requests from 500 speakers over five seconds. A passing paced result cannot override a failed burst. It excludes WAN latency and file transfer.

For standalone query comparisons, load [the synthetic fixture](benchmark-v82.sql) into a disposable database named `csl_benchmark` initialized with V81. Preserve triggers for this run. Compare plans before and after applying V82 using the same server, dataset, cache warmup and client count. Check both sorting and total-count queries. Inspect write costs and index sizes.

A local PostgreSQL 16 comparison used [recording-search.pgbench](recording-search.pgbench) with 8 clients, 2 threads, prepared queries, 10 warmup transactions per client and 100 measured transactions each. Each transaction counted one speaker's recordings and fetched the latest 20. The V81 run averaged 12.396 ms and the V82 run averaged 2.487 ms, with 800 successes each. The sample page plan changed from a top-N sort to an index scan using recording_speaker_history. The runs shared a development machine with other tests. They measure this SQL workload only, before the additional admin latest-variant index.

### Local load result

An isolated Release run on Windows and Docker Desktop used PostgreSQL 16, a 32-connection application pool and the in-process ASP.NET test client. All 1,500 recording searches returned successful HTTP responses. Both simultaneous bursts passed the 300 ms p95 threshold. The driver recorded 75 client operations in the first burst and 64 in the second, including concurrent work.

| Search workload | p95 | p99 | Throughput |
| --- | ---: | ---: | ---: |
| 500 simultaneous speakers | 271.2 ms | 290.6 ms | 1,501.1 requests/s |
| 500 simultaneous speakers with a CSV report | 159.4 ms | 189.2 ms | 2,364.1 requests/s |
| 500 speakers over five seconds | 33.7 ms | 36.3 ms | 100 requests/s offered |

An earlier Release trial with fixed batching and unpooled contexts measured 460.6 ms and 512.9 ms p95 on the two bursts. The earlier unbatched Debug run measured 922.6 ms and 908.3 ms, with a lower paced p95 of 10.9 ms. Build configuration, host scheduling and warm caches can all affect these numbers. These are individual runs. They cannot establish a report speedup or capacity under a sustained mix of operations.

Run the explicit test in PowerShell from the repository root after starting Docker Desktop.

```powershell
dotnet build backend/tests/CodeSwitchLabel.Tests -c Release
& ./backend/tests/CodeSwitchLabel.Tests/bin/Release/net10.0/CodeSwitchLabel.Tests.exe -explicit only -class CodeSwitchLabel.Tests.Integration.RecordingLoadTests -showLiveOutput
```

Before release measure p95 and p99 separately for recording, review, labeling, progress and assignment under mixed load with imports, reports and exports. Capture errors, timeouts, lock waits, pool usage and oldest queued job. Require p95 below 300 ms per interactive operation and overall at 500 users. Report file transfer and media processing separately.
