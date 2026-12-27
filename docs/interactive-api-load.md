# Interactive API burst results

See the [500-user retest](interactive-api-retest.md) for updated results and the 26 additional operations. This page preserves the original baseline.

**Release criteria unmet.** A method and route passes when all 500 requests succeed and the 475th fastest response is under 300 ms. The [request matrix](interactive-api-load.csv) includes p95, p99, failures and HTTP status counts. Filter to `primary=yes` for one row per method and route template. The main fixture takes precedence over supplemental reads. Workflow supersedes three stale-token cases in Main. Password reruns the password change alone after limiting concurrent verify and hash work. Error rows take precedence over latency classification. Status 0 denotes a client exception and −1 denotes a successful HTTP validation response with the wrong accepted count.

Across 201 bursts, the 193 primary results cover 96,500 requests with zero recorded errors. Only 67 operations met the latency gate.

| Method | Tested | Passed | Over target |
| --- | ---: | ---: | ---: |
| GET | 108 | 67 | 41 |
| POST | 55 | 0 | 55 |
| PUT | 16 | 0 | 16 |
| PATCH | 6 | 0 | 6 |
| DELETE | 8 | 0 | 8 |
| Total | 193 | 67 | 126 |

Password changes hit database pool timeouts in Workflow (32 HTTP 500 responses, 25,584.6 ms p95). With a per-process limit of half the logical processor count, the isolated rerun succeeded 500 times but p95 rose to 49,963.4 ms. This trades latency for reliability. Repeat the full workflow before release. Other high p95 measurements include wave merge at 14,904.3 ms and user creation at 14,668.6 ms.

Five reads returned 204 for every call. These measured empty results for the current speaker round, next speaker script, next reviewer video and script, and recording AI review. They do not establish populated-result latency. The harness checks HTTP success and the batch validation count. It does not validate every response field or job completion.

## Workload and limits

Each case launches 500 asynchronous HTTP requests together, one per synthetic account for the selected role. GET cases have a single preflight and 16 warmups. Writes run directly in sequence by route, so later cases can depend on earlier state. Timing covers the in-process HTTP request through buffered response, excluding client setup. This measures a burst, with no sustained arrival rate, browser, network or TLS costs.

- Main uses 100,000 scripts, one million recordings including 1,000 pending, and 500 accounts each for speakers, reviewers, task managers and administrators.
- Review and Coordination use 100,000 scripts, 1,000 pending recordings and synthetic video and task assignments. Workflow adds approved and pending pairs to the smaller recording fixture, import batches, waves and datasets.
- Release binaries run with ASP.NET TestServer and disposable PostgreSQL 16 containers on one development host. External workers are disabled. Storage and media processing use test substitutes and small synthetic payloads. Development authentication limits differ from production. Hardware contention and different data distributions limit comparisons.

## What improved

| Operation | Earlier p95 (ms) | Latest p95 (ms) | Latest failures |
| --- | ---: | ---: | ---: |
| Speaker progress | 37,383.2 | 1,983.0 | 0 |
| Task coordination | 25,904.1 | 5,705.8 | 0 |
| Transcript segment progress | 38,117.6 | 3,277.2 | 0 |

Earlier bursts had 402, 134 and 440 failures respectively, so these are diagnostic comparisons across iterations. The three script contribution paths now complete in 2,151.7–2,609.1 ms p95. The main admin recording search reached 136.7 ms and the admin dashboard reached 249.5 ms.

Changes include batching caller-specific reads, sharing identical in-flight reads where results are independent of the caller, narrowing task queries, moving counts into PostgreSQL, and indexing script comparison keys and domain allocation in V84. The migration keeps existing scripts and marks keys pending until populated. The API checks pending rows during backfill.

## Remaining work

Prioritize task coordination and reviewer recording selection among reads. Profile query counts, database pool waits and lock waits for review submission (9,749.8 ms p95), wave merges and recording uploads. Measure password hashing separately under bounded concurrency while retaining the password work factor. Recheck with populated queues, repeated runs and a production-like network before using these figures for capacity planning.

The controller inventory contains 220 operations. GET /api/recordings has a [separate benchmark](database-v82.md). The following 26 operations lack results in this matrix.

- Five file transfers cover corpus and source-video exports, consent PDF, dataset and job downloads.
- External and media paths cover Google authentication, source quality evaluation, three AI review actions, label suggestions, two video approval actions and script auto-labeling.
- Administrative changes cover consent document upload, three domain mutations and five LLM configuration, key, test and model operations.
- Bulk paths cover dataset export and synchronous script and wave imports.

## Reproduce

Run from the repository root on Windows with Docker and the .NET 10 SDK. Each explicit test provisions a fresh database. The runner returns a failure when any case misses the gate. Inspect the BURST and INVALID output even when the process exits unsuccessfully.

```powershell
dotnet build backend/tests/CodeSwitchLabel.Tests -c Release
$exe = "./backend/tests/CodeSwitchLabel.Tests/bin/Release/net10.0/CodeSwitchLabel.Tests.exe"
foreach ($case in "InteractiveBursts", "ReviewBursts", "WorkflowBursts", "CoordinationBursts", "PasswordBurst") {
    & $exe -explicit only -method "CodeSwitchLabel.Tests.Integration.InteractiveLoadTests.$case" -showLiveOutput
}
```
