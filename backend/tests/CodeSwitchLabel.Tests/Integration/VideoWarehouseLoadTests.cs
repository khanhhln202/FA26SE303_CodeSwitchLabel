using System.Collections.Concurrent;
using System.Diagnostics;
using CodeSwitchLabel.Tests.Infrastructure;
using Npgsql;

namespace CodeSwitchLabel.Tests.Integration;

public sealed class VideoWarehouseLoadTests(ITestOutputHelper output)
{
    [Fact(Explicit = true)]
    public async Task ReplayVideoRefresh()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var fixture = new DatabaseFixture { DisableExternalWorkers = true };
        await fixture.InitializeAsync();
        await using var db = new NpgsqlConnection(fixture.ConnectionString);
        await db.OpenAsync(ct);
        await using var seed = new NpgsqlCommand("""
            INSERT INTO source_video(youtube_url,submitted_by,status,created_at)
            SELECT 'bench/'||i,(SELECT user_id FROM app_user WHERE email='admin@codeswitchlabel.local'),
                (CASE WHEN i%5=0 THEN 'queued' ELSE 'ready_for_transcript_review' END)::source_video_status,
                now()-i*interval '1 second' FROM generate_series(1,1000) i;
            INSERT INTO source_segment(source_video_id,position,start_sec,end_sec,text)
            SELECT source_video_id,i,i,i+1,'sample' FROM source_video
            CROSS JOIN LATERAL generate_series(1,CASE WHEN youtube_url='bench/1' THEN 5000 ELSE 20 END) i
            WHERE status<>'queued' AND youtube_url LIKE 'bench/%';
            ANALYZE;
            SELECT source_video_id FROM source_video WHERE youtube_url='bench/1';
            """, db);
        var id = (long)(await seed.ExecuteScalarAsync(ct))!;
        using var client = fixture.CreateClientWithAuth(await fixture.GetManagerTokenAsync());
        const string path = "/api/task-manager/source-videos";
        var pages = new ConcurrentBag<double>();
        var details = new ConcurrentBag<double>();
        async Task Request(string url, ConcurrentBag<double> samples)
        {
            var start = Stopwatch.GetTimestamp();
            using var response = await client.GetAsync(url, ct);
            response.EnsureSuccessStatusCode();
            samples.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        async Task Refresh()
        {
            Task Page(int p) => Request($"{path}?page={p}&pageSize=100", pages);
            await Page(1);
            foreach (var batch in Enumerable.Range(2, 9).Chunk(4))
                await Task.WhenAll(batch.Select(Page));
            await Request($"{path}/{id}", details);
        }
        void Report(int clients, string endpoint, ConcurrentBag<double> samples)
        {
            var sorted = samples.Order().ToArray();
            output.WriteLine($"{clients} clients {endpoint} n={sorted.Length} p50={sorted[sorted.Length/2]:F2}ms p95={sorted[(int)Math.Ceiling(sorted.Length*.95)-1]:F2}ms");
        }
        var fast = Environment.GetEnvironmentVariable("VIDEO_BENCH_FAST") == "1";
        foreach (var clients in new[] { 1, 5 })
        {
            await Refresh();
            pages.Clear();
            details.Clear();
            for (int round = 0; round < 40; round++)
            {
                var start = Stopwatch.GetTimestamp();
                await Task.WhenAll(Enumerable.Range(0, clients).Select(_ => Refresh()));
                var wait = TimeSpan.FromSeconds(15) - Stopwatch.GetElapsedTime(start);
                if (!fast && round < 39 && wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            }
            Report(clients, "list", pages);
            Report(clients, "detail", details);
        }
    }
}
