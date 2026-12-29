# Video hội thoại backend rollout

## Deployment

1. Drain or stop every old API worker before starting the new version. Old workers use a different advisory lock and cannot honor the new ownership checks.
2. Apply V90 through the existing migration ledger. The migration adds three nullable columns and an index. Schedule the index build during low traffic because it can block writes. Fresh installations use the V90 schema dump.
3. Set the same `SOURCE_VIDEO_GLOBAL_SLOTS` on every production Compose replica. The equivalent .NET setting is `SourceCorpus__GlobalSlots`. Start at 1. Each active slot needs a dedicated PostgreSQL session and a separate job context. Session locks require direct or session-pooled PostgreSQL connections.
4. Verify an upload reaches transcript review, a temporary error leaves other videos eligible, and exports continue while a video runs. The default heartbeat is 15 seconds and the lease expires after 90 seconds. Legacy processing rows without a heartbeat use the process timeout plus 120 seconds.
5. In staging, compare 1 and 2 slots on the same short and long audio batch. Check worker stage durations, queue wait, videos per hour, ASR memory, HTTP 429s, duplicate segments and API p95. Keep 1 if throughput fails to improve or errors, memory pressure or latency increase. The local API benchmark below does not measure transcription capacity.

## Rollback

Drain workers and restart all replicas with one slot to reduce load. Before reverting code, stop all workers, inspect processing rows and delayed retries, and reconcile interrupted jobs. Older workers ignore retry timestamps. Keep the additive schema and existing audio keys. Confirm processing resumes and previously published audio still plays.

## Local API benchmark

The explicit test in `VideoWarehouseLoadTests.cs` uses an isolated PostgreSQL fixture with 1,000 synthetic videos and a detail response containing 5,000 segments. Each client requests ten pages in the frontend's batches of up to four, then one detail. The default schedule runs 40 rounds per client count at 15-second intervals. Set `VIDEO_BENCH_FAST=1` for back-to-back rounds.

From the repository root on Windows, build the tests and run the benchmark with Docker available.

```powershell
dotnet build backend/tests/CodeSwitchLabel.Tests
& backend/tests/CodeSwitchLabel.Tests/bin/Debug/net10.0/CodeSwitchLabel.Tests.exe -class CodeSwitchLabel.Tests.Integration.VideoWarehouseLoadTests -explicit only -showLiveOutput
```

One accelerated Debug run per revision recorded 2,640 measured HTTP requests each. Other tests ran concurrently on the same host. Treat differences as local observations, not production guarantees.

| Clients | Endpoint | Original p50 / p95 (ms) | Updated p50 / p95 (ms) |
|---|---|---:|---:|
| 1 | List page | 32.75 / 58.55 | 29.64 / 44.82 |
| 1 | Detail | 57.61 / 115.48 | 57.90 / 80.32 |
| 5 | List page | 69.85 / 125.47 | 63.84 / 109.54 |
| 5 | Detail | 68.34 / 120.06 | 67.20 / 99.92 |
