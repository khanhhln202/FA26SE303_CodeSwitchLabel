using System.Net;
using System.Text.Json;
using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Services.Implementations;
using CodeSwitchLabel.Services.Options;
using CodeSwitchLabel.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace CodeSwitchLabel.Tests.Integration;

[Collection("Database")]
public sealed class LabelRetryTests(DatabaseFixture fixture)
{
    [Fact]
    public async Task UnauthorizedSurvivesRestartUntilKeyChanges()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = NpgsqlDataSource.Create(fixture.ConnectionString);
        var id = Guid.NewGuid();
        LlmTarget Target(string key) => new("initial", 1, "test", "https://example.org/v1", "test", key, 5)
            { ConfigId = id };
        var original = new LlmModelHealthService(db, TimeProvider.System);
        await original.BlockAsync(Target("old"), 401, null, ct);
        var restarted = new LlmModelHealthService(db, TimeProvider.System);
        Assert.NotNull(await restarted.ReadAsync(Target("old"), ct));
        Assert.Null(await restarted.ReadAsync(Target("new"), ct));
    }

    [Theory]
    [InlineData(false, "reviewer")]
    [InlineData(false, "llm_initial")]
    [InlineData(true, "reviewer")]
    public async Task ConcurrentWorkersOnlyRetryMissingUnreviewedRowsAfterRestart(bool editDuringLoad, string existingSource)
    {
        var ct = TestContext.Current.CancellationToken;
        using var scope = fixture.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeSwitchLabelDbContext>();
        var url = $"https://example.org/{Guid.NewGuid()}";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO source_video(youtube_url,status,submitted_by)
            SELECT {url},'ready_for_label_review',user_id FROM app_user LIMIT 1
            """, ct);
        var video = await db.SourceVideos.SingleAsync(v => v.YoutubeUrl == url, ct);
        try
        {
            var rows = Enumerable.Range(1, 3).Select(i => new SourceSegment
            {
                SourceVideoId = video.SourceVideoId, Position = i, StartSec = i, EndSec = i + 1, Text = "alpha"
            }).ToArray();
            using var http = new HttpClient(new Replies());
            SourceVideoService Service(IServiceProvider sp)
            {
                var monitor = new Mock<IOptionsMonitor<LlmOptions>>();
                monitor.Setup(x => x.Get(LlmOptions.CrossCheckSectionName)).Returns(new LlmOptions());
                var config = new LlmConfigStore(Options.Create(new LlmOptions
                    { Endpoint = "https://example.org/v1", Model = "test" }), monitor.Object);
                var pipeline = new LabelingPipeline(new LlmTransport(http, TimeProvider.System,
                    NullLogger<LlmTransport>.Instance), config, NullLogger<LabelingPipeline>.Instance);
                return ActivatorUtilities.CreateInstance<SourceVideoService>(sp, pipeline);
            }
            await Service(scope.ServiceProvider).SuggestSegmentLabelsAsync(rows, ct, background: true);
            db.SourceSegments.AddRange(rows);
            await db.SaveChangesAsync(ct);
            Assert.Null(rows[0].PendingRetry);
            Assert.Equal(LabelingPipeline.Verified, rows[0].LabelSuggestionSource);
            Assert.NotNull(rows[1].PendingRetry);
            rows[1].PendingRetry!.NextAttemptAt = DateTimeOffset.UtcNow.AddMinutes(-1);
            rows[2].PendingRetry!.NextAttemptAt = DateTimeOffset.UtcNow.AddMinutes(-1);
            rows[2].TaggedText = "[vi]alpha";
            rows[2].LabelSuggestionSource = existingSource;
            await db.SaveChangesAsync(ct);
            using var a = fixture.CreateScope();
            using var b = fixture.CreateScope();
            if (editDuringLoad)
            {
                // Commit on a separate connection after EF has read the stale segment.
                var worker = a.ServiceProvider.GetRequiredService<CodeSwitchLabelDbContext>();
                worker.ChangeTracker.Tracked += (_, args) =>
                {
                    if (args.Entry.Entity is SourceSegment segment && segment.Position == 2)
                        db.Database.ExecuteSqlInterpolated($"""
                            UPDATE source_video SET updated_at=now() WHERE source_video_id={video.SourceVideoId};
                            UPDATE source_segment SET tagged_text='[vi]alpha', label_suggestion_source='reviewer'
                            WHERE source_segment_id={segment.SourceSegmentId}
                            """);
                };
                Assert.True(await Service(a.ServiceProvider).RetryPendingLabelsAsync(ct));
                db.ChangeTracker.Clear();
                var edited = await db.SourceSegments.SingleAsync(s => s.SourceSegmentId == rows[1].SourceSegmentId, ct);
                Assert.Equal("reviewer", edited.LabelSuggestionSource);
                Assert.Equal("[vi]alpha", edited.TaggedText);
                return;
            }
            await Task.WhenAll(Service(a.ServiceProvider).RetryPendingLabelsAsync(ct),
                Service(b.ServiceProvider).RetryPendingLabelsAsync(ct));
            db.ChangeTracker.Clear();
            var saved = await db.SourceSegments.Include(x => x.PendingRetry)
                .Where(x => x.SourceVideoId == video.SourceVideoId).OrderBy(x => x.Position).ToListAsync(ct);
            Assert.All(saved, x => Assert.Null(x.PendingRetry));
            Assert.Equal("en", saved[0].Language);
            Assert.Equal("en", saved[1].Language);
            Assert.Equal(LabelingPipeline.Verified, saved[1].LabelSuggestionSource);
            Assert.Equal("test", Assert.Single(saved[1].LabelModels!));
            Assert.Equal("[vi]alpha", saved[2].TaggedText);
            Assert.Equal(existingSource, saved[2].LabelSuggestionSource);
        }
        finally
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM source_video WHERE youtube_url={url}", ct);
        }
    }

    private sealed class Replies : HttpMessageHandler
    {
        private int calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            using var batch = JsonDocument.Parse(payload.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!);
            var call = Interlocked.Increment(ref calls);
            var id = (call + 1) / 2;
            Assert.InRange(call, 1, 4);
            if (call % 2 == 0)
                Assert.Equal("alpha", batch.RootElement[0].GetProperty("proposedAlignment")[0].GetProperty("source").GetString());
            Assert.Equal(call == 1 ? new[] { 1, 2, 3 } : new[] { id },
                batch.RootElement.EnumerateArray().Select(x => x.GetProperty("id").GetInt32()).ToArray());
            var content = JsonSerializer.Serialize(new[] { new { id, labels = new[] { "en" },
                alignment = new[] { new { source = "alpha", target = "an-pha" } } } });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content } } } }))
            };
        }
    }
}
