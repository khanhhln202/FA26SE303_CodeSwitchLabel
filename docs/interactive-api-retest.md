# 500-user API retest

**The 300 ms release target is unmet.** The [route-by-route results](interactive-api-retest.csv) cover 219 distinct method and route combinations, including the 26 left out of the [initial matrix](interactive-api-load.md). GET /api/recordings remains in its [separate benchmark](database-v82.md).

| Group | Routes | Passed | Over 300 ms or equal | Request errors |
| --- | ---: | ---: | ---: | ---: |
| Previously over target | 126 | 4 | 122 | 0 |
| Previously passing | 67 | 59 | 8 | 0 |
| Newly covered | 26 | 2 | 18 | 6 |
| Total | 219 | 65 | 148 | 6 |

Of 109,500 primary requests, 106,510 returned 2xx. The other 2,990 returned 409 or 429. No primary result had HTTP 500 responses. Earlier failed merge attempts remain in the CSV.

Of the original 126 misses, 48 were faster on this retest. Four crossed the threshold. Eight of the previous 67 passes exceeded it, including the consent read, current speaker round, rejected recordings, contribution and proposal histories, reviewer task list, task list and domain pool scripts. A single retest cannot distinguish host variability from a code regression.

| Newly passing read | Previous p95 (ms) | Retest p95 (ms) |
| --- | ---: | ---: |
| Topics | 452.4 | 69.3 |
| Reviewer rejection reasons | 330.6 | 214.8 |
| User detail | 306.4 | 229.4 |
| Assignable videos | 302.1 | 258.7 |

The 26 new operations comprise 13,000 measured requests. All 500 calls succeeded on 20 operations at the HTTP level. Two met the p95 target, LLM test-all at 194.5 ms and LLM model listing at 173.0 ms. Both use a local HTTP substitute. Test-all measures a single configured model. The other six operations rejected some callers.

| Contended operation | Successful | Rejected | Explanation |
| --- | ---: | ---: | --- |
| Completed job download | 3 | 497 | 429, shared transfer limit |
| Dataset download | 1 | 499 | 429, shared transfer limit |
| Direct dataset export | 1 | 499 | 429, shared transfer limit |
| LLM configuration save | 1 | 499 | 409, same starting version |
| LLM key update | 1 | 499 | 409, same starting version |
| Domain creation | 3 | 497 | 409, concurrent allocation of limited identifier digits |

Latency for those rows includes rejections. It does not measure the p95 of 500 completed transfers or edits. Domain creation can collide even before all six available digits have been allocated. Domain rename and delete target a shared record. Repeated successful calls do not represent 500 independently persisted changes.

## Findings and changes

- Credential lookup now batches simultaneous email reads. [V85](../migrations/V85__interactive_lookups.sql) indexes the lowercase expression used by the login query. No user data is rewritten. Simultaneous topic reads share work after the inactive-topic permission check. Topic listing went from 452.4 to 69.3 ms.
- Submission counts are grouped by task and assignee. In the initial full-size rerun, PostgreSQL statistics showed over 53 million tuples read by sequential scans of task_assignment. On a temporary copy of 2,000 rows, the new task and status index changed an exclusion filter from a sequential scan discarding 1,999 rows to an index-only plan with one heap fetch. The older partial index only covers active and completed assignments.
- The quality endpoint previously failed 500 out of 500 calls during ASP.NET validation. Moving validation metadata to constructor parameters fixed the server error. With one synthetic example per call, p95 was 646.0 ms.
- Labeling loads model settings asynchronously before checking model availability. Auto-label p95 fell from 29,408.8 to 479.9 ms, and suggested labels from 30,641.8 to 1,767.6 ms. The earlier run also had invalid synthetic model content. These figures include fixture changes and cannot isolate the effect of the code alone.
- Consent publication now serializes writers in a transaction, deactivating the previous version before inserting its replacement. Concurrent publication went from 498 server errors to 500 successful creations at 6,117.8 ms p95.
- Merge requests previously exhausted the PostgreSQL connection pool. Wave selection now locks source rows in a single ordered query. Eligibility uses SQL existence checks instead of loading the entire graph of recordings, proposals and tasks. Wave-only requests skip import and free-batch reads.

| Focused case | Earlier in this run (ms) | Final p95 (ms) | HTTP 500 count before → after |
| --- | ---: | ---: | ---: |
| Wave merge | 17,476.4 | 5,804.9 | 277 → 0 |
| Recording batch merge | 25,070.2 | 4,751.0 | 203 → 0 |
| Task coordination | 5,982.4 | 7,793.6 | 0 → 0 |
| Speaker progress | 1,913.8 | 2,371.7 | 0 → 0 |

The focused merge tests use the same source count but run immediately after seeding, without the preceding workflow writes. Both did better than the original baseline too. The assignment rerun used one million recordings and overlapped regression testing. All 11 assignment cases missed 300 ms. The improvement in the SQL plan does not establish an API speedup.

The longest delays remain in password changes, account operations, AI review, video approval and task writes. Preserve bcrypt cost, measure the CPU budget for authentication separately, and profile database lock waits and round trips under sustained traffic before raising concurrency. File transfers and shared administrator edits require separate capacity and contention tests.

## How to read the matrix

The test uses Release binaries, ASP.NET TestServer and disposable PostgreSQL 16. Each burst starts 500 asynchronous calls, one per synthetic account. The main fixture contains 100,000 scripts and one million recordings. The [original workload notes](interactive-api-load.md) describe the smaller fixtures. The remaining suite uses the workflow and video seeds, one approved source for export and small synthetic files. Its GETs run without warmup so rejected preflights cannot hide transfer contention. The other GETs use 17 warmups. Background workers are disabled. HTTP 202 means the job was accepted. No real Google tokens, paid provider calls, object store or media processing were used.

The gate requires zero errors and p95 below 300 ms. Timings include all responses, including rejections. The harness checks imported and validated counts for single-row imports. Other successes are based on HTTP status. Empty responses, already processed AI pairs, skipped batch items and a 200 probe response do not establish completed downstream work. Single bursts on a shared host are sensitive to scheduling. Some database seeding and regression work overlapped other suites. Treat before and after numbers as observations, not causal estimates or production capacity.

Filter to `primary=yes` for one row per method and normalized route. Assignment and Merge are targeted follow-ups. Interactive takes precedence over duplicates from the smaller Workflow and Review fixtures. All attempts remain visible. Remaining, Interactive and Workflow ran before the assignment index, and the two targeted suites used the final build. The baseline columns come from the primary rows of [the earlier CSV](interactive-api-load.csv).

## Reproduction

From the repository root on Windows, use PowerShell 7, .NET 10, Docker and Node.js. Keep the output directory private because raw test logs contain local fixture configuration. An explicit suite fails its assertion if any route misses the gate. The report generator checks for all expected measurements and rejects partial logs.

```powershell
dotnet build backend/tests/CodeSwitchLabel.Tests -c Release
$exe = "./backend/tests/CodeSwitchLabel.Tests/bin/Release/net10.0/CodeSwitchLabel.Tests.exe"
$logs = New-Item -ItemType Directory -Path (Join-Path $env:TEMP ([guid]::NewGuid()))
foreach ($name in 'Remaining','Interactive','Workflow','Review','Coordination','Assignment','Merge') {
    $case = "${name}Bursts"
    & $exe -explicit only -method "CodeSwitchLabel.Tests.Integration.InteractiveLoadTests.$case" -showLiveOutput *> (Join-Path $logs "$case.log")
}
node scripts/interactive-load-report.mjs $logs.FullName
```

