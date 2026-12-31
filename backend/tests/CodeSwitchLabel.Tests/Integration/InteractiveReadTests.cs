using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Repositories.Repositories;
using CodeSwitchLabel.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodeSwitchLabel.Tests.Integration;

[Collection("Database")]
[Trait("Category", "Integration")]
public sealed class InteractiveReadTests(DatabaseFixture fixture)
{
    [Fact]
    public async Task AuthBatchesPreserveAccountOrderDuplicatesAndMissingUsers()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var scope = fixture.ApiServices.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeSwitchLabelDbContext>();
        var reads = scope.ServiceProvider.GetRequiredService<InteractiveReads>();
        var users = await db.AppUsers.AsNoTracking().Include(u => u.Role)
            .Where(u => u.Email.EndsWith("@codeswitchlabel.local")).OrderBy(u => u.UserId).ToArrayAsync(ct);
        Assert.Contains(users, u => u.Role.RoleName == RoleName.TaskManager);
        var ids = users.Select(u => u.UserId).Append(-1L).ToArray();
        var results = await Task.WhenAll(Enumerable.Range(0, 500).Select(i => reads.AccountAsync(ids[i % ids.Length], ct)));
        for (var i = 0; i < results.Length; i++)
        {
            var index = i % ids.Length;
            if (index == users.Length) Assert.Null(results[i]);
            else
            {
                var user = users[index];
                Assert.Equal(user.Role.RoleName, results[i]!.Role);
                Assert.Equal(user.Status, results[i]!.Status);
                Assert.True(user.PasswordHash == results[i]!.PasswordHash);
            }
        }
    }

    [Fact]
    public async Task ConcurrentLoginLookupsRespectNormalizedEmailAndLoadRoles()
    {
        var ct = TestContext.Current.CancellationToken;
        var emails = new[] { " SPEAKER1@codeswitchlabel.local ", "admin@codeswitchlabel.local", "missing@example.invalid" };
        var users = await Task.WhenAll(Enumerable.Range(0, 24).Select(async i =>
        {
            await using var scope = fixture.ApiServices.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<IUserRepository>().GetByEmailAsync(emails[i % 3], ct);
        }));
        for (var i = 0; i < users.Length; i += 3)
        {
            Assert.Equal(RoleName.Speaker, users[i]!.Role.RoleName);
            Assert.Equal(RoleName.Admin, users[i + 1]!.Role.RoleName);
            Assert.Null(users[i + 2]);
        }
        Assert.Equal(16, users.OfType<object>().Distinct(ReferenceEqualityComparer.Instance).Count());
    }

    [Fact]
    public async Task SourceQualityValidatesNestedExamplesBeforeCallingProviders()
    {
        using var admin = fixture.CreateClientWithAuth(await fixture.GetAdminTokenAsync());
        using var response = await admin.PostAsync("/api/admin/source-video-quality/evaluate",
            System.Net.Http.Json.JsonContent.Create(new { examples = new[] { new { text = "Xin chào" } } }),
            TestContext.Current.CancellationToken);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task LookupHandlesPendingLegacyRowsEditsAndDeletes()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var scope = fixture.ApiServices.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeSwitchLabelDbContext>();
        var scripts = new ScriptRepository(db);
        var id = "s_011" + Random.Shared.NextInt64(100000000, 999999999);
        var unique = Guid.NewGuid().ToString("N");
        var original = $"[vi]Chào   [en]WORLD [vi]{unique}";
        var equivalent = $"Chào world {unique}";
        var edited = $"CẬP NHẬT {unique}";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO script(script_id,cs_content,vi_content,domain,created_by)
            SELECT {id},{original},{unique},'ItTechnology',user_id
            FROM app_user WHERE email='admin@codeswitchlabel.local'
            """, ct);
        try
        {
            Assert.True(await scripts.ContentExistsAsync(equivalent, ct));
            Assert.True(await scripts.ContentExistsAsync(original, ct));
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE script SET cs_content={edited} WHERE script_id={id}", ct);
            await scripts.BackfillLookupAsync(ct);
            Assert.False(await scripts.ContentExistsAsync(original, ct));
            Assert.True(await scripts.ContentExistsAsync(edited.ToLowerInvariant(), ct));
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE script SET cs_content={original} WHERE script_id={id}", ct);
            Assert.True(await scripts.ContentExistsAsync(original, ct));
            Assert.False(await scripts.ContentExistsAsync(edited, ct));
            await tx.RollbackAsync(ct);
        }
        finally
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM script_queue WHERE script_id={id};
                DELETE FROM script WHERE script_id={id}
                """, CancellationToken.None);
        }
        Assert.False(await scripts.ContentExistsAsync(edited, ct));
    }

    [Fact]
    public async Task PooledContextClearsAuditIdentityOnBothDisposalPaths()
    {
        using (var first = fixture.ApiServices.CreateScope())
            first.ServiceProvider.GetRequiredService<CodeSwitchLabelDbContext>().AuditUserId = 12345;
        await using (var next = fixture.ApiServices.CreateAsyncScope())
        {
            var db = next.ServiceProvider.GetRequiredService<CodeSwitchLabelDbContext>();
            Assert.Null(db.AuditUserId);
            db.AuditUserId = 54321;
        }
        using var last = fixture.ApiServices.CreateScope();
        Assert.Null(last.ServiceProvider.GetRequiredService<CodeSwitchLabelDbContext>().AuditUserId);
    }

    [Fact]
    public async Task ConcurrentPagesMatchIndividualReadsAndKeepTheirOwners()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var scope = fixture.ApiServices.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeSwitchLabelDbContext>();
        var reads = scope.ServiceProvider.GetRequiredService<InteractiveReads>();
        var unique = Guid.NewGuid().ToString("N");
        var owners = await db.Database.SqlQuery<long>($"""
            INSERT INTO app_user(role_id,full_name,email,password_hash)
            SELECT role_id,'Test reader', {unique} || n || '@example.invalid','disabled'
            FROM role CROSS JOIN generate_series(1,2) n WHERE role_name='speaker'
            RETURNING user_id AS "Value"
            """).ToArrayAsync(ct);
        Assert.Equal(2, owners.Length);
        var id = "s_011" + Random.Shared.NextInt64(100000000, 999999999);
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO script(script_id,cs_content,vi_content,domain,created_by)
                VALUES ({id},{unique},{unique},'ItTechnology',{owners[0]})
                """, ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO recording(recording_id,script_id,speaker_id,sentence_variant,cloud_link,duration_sec,qc_metrics)
                SELECT 'r_' || v || '_' || substr({id},3) || '_u' || u, {id},u,
                       (CASE v WHEN 'cs' THEN 'code_switching' ELSE 'pure_vietnamese' END)::sentence_variant,
                       'test/' || u || v, 2.5, jsonb_build_object('test', true)
                FROM unnest({owners}) u CROSS JOIN unnest(ARRAY['cs','vi']) v
                """, ct);

            var individual = new RecordingRepository(db);
            var baseline = new Dictionary<long, string[]>();
            foreach (var owner in owners)
            {
                var page = await individual.SearchAsync(owner, null, null, null, null, null, 1, 10, default, ct);
                baseline.Add(owner, page.Items.Select(r => r.RecordingId).ToArray());
            }
            var tasks = Enumerable.Range(0, 96).Select(async i =>
            {
                var owner = owners[i % 2];
                var page = i % 3 + 1;
                var result = await reads.HistoryAsync(owner, page, 1, ct);
                Assert.Equal(2, result.Total);
                Assert.Equal(baseline[owner].Skip(page - 1).Take(1), result.Items.Select(r => r.RecordingId));
                Assert.All(result.Items, item =>
                {
                    Assert.Equal(owner, item.SpeakerId);
                    Assert.Equal(2.5m, item.DurationSec);
                    Assert.Contains("true", item.QcMetrics);
                });
            });
            await Task.WhenAll(tasks);

            var pairs = await Task.WhenAll(Enumerable.Range(0, 48)
                .Select(i => reads.PairPageAsync(owners[i % 2], i % 3 + 1, 1, ct)));
            for (int i = 0; i < pairs.Length; i++)
            {
                Assert.Equal(1, pairs[i].Total);
                Assert.Equal(i % 3 == 0 ? new[] { id } : Array.Empty<string>(), pairs[i].Scripts);
            }

            var profiles = await Task.WhenAll(Enumerable.Range(0, 48)
                .Select(i => reads.ProfileAsync(owners[i % 2], ct)));
            Assert.Equal(48, profiles.Distinct(ReferenceEqualityComparer.Instance).Count());
            var takes = await Task.WhenAll(Enumerable.Range(0, 48)
                .Select(i => reads.RecordingAsync(baseline[owners[i % 2]][0], ct)));
            Assert.Equal(48, takes.Distinct(ReferenceEqualityComparer.Instance).Count());
            for (var i = 0; i < profiles.Length; i++)
            {
                Assert.Equal(owners[i % 2], profiles[i]!.UserId);
                Assert.Equal(owners[i % 2], takes[i]!.SpeakerId);
            }
            Assert.Equal((2, 0, 0, 2, 0), await reads.TotalsAsync(owners[0], ct));
            Assert.Equal((0, 0, 0, 0, 0), await reads.TotalsAsync(-1, ct));
            Assert.Null(await reads.RecordingAsync("missing", ct));

            using var cancelled = new CancellationTokenSource();
            var abandoned = reads.AccountAsync(owners[0], cancelled.Token);
            cancelled.Cancel();
            var valid = reads.AccountAsync(owners[1], ct);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned);
            Assert.Equal(UserStatus.Active, (await valid)!.Status);
            Assert.Null(await reads.AccountAsync(-1, ct));

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE app_user SET status='inactive' WHERE user_id={owners[1]}
                """, ct);
            Assert.Equal(UserStatus.Inactive, (await reads.AccountAsync(owners[1], ct))!.Status);
            Assert.Equal(UserStatus.Active, (await reads.AccountAsync(owners[0], ct))!.Status);
        }
        finally
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM recording WHERE speaker_id = ANY({owners});
                DELETE FROM script_queue WHERE script_id = {id} AND EXISTS
                  (SELECT FROM script WHERE script_id={id} AND created_by=ANY({owners}));
                DELETE FROM script WHERE script_id={id} AND created_by=ANY({owners});
                DELETE FROM app_user WHERE user_id=ANY({owners})
                """, CancellationToken.None);
        }
    }
}
