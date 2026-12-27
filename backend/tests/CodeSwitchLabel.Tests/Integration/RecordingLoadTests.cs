using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using CodeSwitchLabel.Api.BackgroundJobs;
using CodeSwitchLabel.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace CodeSwitchLabel.Tests.Integration;

// Run explicitly, with its own disposable database. Never seed the shared integration fixture.
public sealed class RecordingLoadTests(ITestOutputHelper output)
{
    [Fact(Explicit = true)]
    public async Task RecordingSearchWithConcurrentReport()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var fixture = new DatabaseFixture();
        await fixture.InitializeAsync();
        await SeedAsync(fixture, ct);
        var tokens = new List<string>();
        for (var i = 1; i <= 500; i++)
            tokens.Add(await fixture.GetAccessTokenAsync($"bench{i}@example.invalid"));

        async Task<double> Search(string token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/recordings?page=1&pageSize=20");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var timer = Stopwatch.StartNew();
            using var response = await fixture.Client.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            return timer.Elapsed.TotalMilliseconds;
        }
        await Search(tokens[0]);
        await Task.WhenAll(tokens.Take(32).Select(Search));
        using var admin = fixture.CreateClientWithAuth(await fixture.GetAdminTokenAsync());
        await using var scope = fixture.ApiServices.CreateAsyncScope();
        var services = scope.ServiceProvider;
        using var worker = new ExportWorker(services.GetRequiredService<IServiceScopeFactory>(),
            services.GetRequiredService<ILogger<ExportWorker>>());
        // Profile at the driver boundary. This measures in-flight commands rather than HTTP
        // scheduling, and deliberately omits SQL parameters and any user identifiers.
        var commands = new System.Collections.Concurrent.ConcurrentQueue<double>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Npgsql",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                if (activity.Kind == ActivityKind.Client) commands.Enqueue(activity.Duration.TotalMilliseconds);
            }
        };
        ActivitySource.AddActivityListener(listener);
        var results = new List<double>();
        foreach (var withReport in new[] { false, true })
        {
            if (withReport)
            {
                using var submit = await admin.PostAsJsonAsync("/api/admin/jobs", new { kind = "report" }, ct);
                submit.EnsureSuccessStatusCode();
            }
            commands.Clear();
            var report = withReport ? worker.ProcessAsync(services, "report", 4, ct) : Task.FromResult(true);
            var wall = Stopwatch.StartNew();
            var sample = await Task.WhenAll(tokens.Select(Search));
            wall.Stop();
            Assert.True(await report);
            Array.Sort(sample);
            results.Add(sample[474]);
            var durations = commands.Order().ToArray();
            if (durations.Length > 0)
                output.WriteLine($"Npgsql client operations={durations.Length}, p95={durations[(int)Math.Ceiling(durations.Length * .95) - 1]:F1} ms");
            output.WriteLine($"report={withReport}, n=500, p95={sample[474]:F1} ms, p99={sample[494]:F1} ms, requests/s={500 / wall.Elapsed.TotalSeconds:F1}");
        }
        // Measure paced traffic separately. It cannot override the simultaneous burst gate.
        var paced = await Task.WhenAll(tokens.Select(async (token, index) =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(index * 10), ct);
            return await Search(token);
        }));
        Array.Sort(paced);
        output.WriteLine($"500 speakers staggered over 5 seconds: p95={paced[474]:F1} ms, p99={paced[494]:F1} ms");
        Assert.All(results, p95 => Assert.True(p95 < 300, $"p95 {p95:F1} ms exceeds target"));
    }

    internal static async Task SeedAsync(DatabaseFixture fixture, CancellationToken ct, bool pendingOnly = false)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync(ct);
        // Bulk build the read fixture without producing a million synthetic audit events.
        // SET LOCAL ends with this transaction. Production migrations never change trigger settings.
        await using var seed = new NpgsqlCommand("""
            BEGIN;
            SET LOCAL session_replication_role = replica;
            SET LOCAL synchronous_commit = off;
            SET LOCAL maintenance_work_mem = '128MB';
            INSERT INTO app_user (role_id,full_name,email,password_hash)
            SELECT (SELECT role_id FROM role WHERE role_name='speaker'), 'Benchmark '||n,
                   'bench'||n||'@example.invalid','disabled' FROM generate_series(1,500) n;
            INSERT INTO script(script_id,cs_content,vi_content,domain,created_by,status)
            SELECT 's_011'||lpad(n::text,6,'0'), '[vi]Xin [en]test [vi]mã '||n, '[vi]Thử mã '||n, 'ItTechnology',1,'validated'
            FROM generate_series(1,100000) n;
            INSERT INTO script_lookup(script_id, comparison_key)
            SELECT script_id, 'xin test mã '||n FROM generate_series(1,100000) n
            JOIN script ON script_id='s_011'||lpad(n::text,6,'0');
            WITH speakers AS (
                SELECT user_id, row_number() OVER (ORDER BY user_id)-1 AS pos
                FROM app_user WHERE email LIKE 'bench%@example.invalid'
            )
            INSERT INTO recording(recording_id,script_id,speaker_id,sentence_variant,cloud_link,duration_sec,status,recorded_at)
            SELECT 'r_'||v||'_011'||lpad(n::text,6,'0')||'_u'||user_id, 's_011'||lpad(n::text,6,'0'), user_id,
                   (CASE v WHEN 'cs' THEN 'code_switching' ELSE 'pure_vietnamese' END)::sentence_variant,
                   'synthetic/'||user_id||'/'||n||v,3,'approved',now()-n*interval '1 second'
            FROM generate_series(1,@recordedScripts) n CROSS JOIN generate_series(0,4) k
            CROSS JOIN unnest(ARRAY['cs','vi']) v CROSS JOIN speakers WHERE pos=(n*5+k)%500;
            INSERT INTO recording_pair_index SELECT * FROM recording_pair_source;
            COMMIT;
            ANALYZE;
            """, connection) { CommandTimeout = 600 };
        seed.Parameters.AddWithValue("recordedScripts", pendingOnly ? 100 : 100000);
        await seed.ExecuteNonQueryAsync(ct);
        // Give the bulk-loaded table the same visibility map as the vacuumed pgbench dataset.
        await using (var vacuum = new NpgsqlCommand("VACUUM ANALYZE recording", connection) { CommandTimeout = 180 })
            await vacuum.ExecuteNonQueryAsync(ct);
        await connection.CloseAsync();
    }
}
