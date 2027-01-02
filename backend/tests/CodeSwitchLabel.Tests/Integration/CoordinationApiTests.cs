using CodeSwitchLabel.Repositories.Enums;
using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeSwitchLabel.Tests.Infrastructure;

namespace CodeSwitchLabel.Tests.Integration;

[Collection("Database")]
[Trait("Category", "Integration")]
public class CoordinationApiTests(DatabaseFixture fixture) : ApiTestBase(fixture)
{
    [Theory]
    [InlineData(200, 200)]
    [InlineData(500, 500)]
    [InlineData(501, 500)]
    public async Task TaskListAllowsSamplePageSizes(int requested, int expected)
    {
        var result = await GetAsync($"/api/tasks?pageSize={requested}", await GetManagerTokenAsync());
        result.EnsureSuccessStatusCode();
        var page = await result.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal(expected, page.GetProperty("pageSize").GetInt32());
    }

    [Theory]
    [InlineData("Recording", "recording-review", 28)]
    [InlineData("Contribution", "contribution-review", 11)]
    public async Task SampleDaysCountStartDateInVietnam(string type, string route, int duration)
    {
        var token = await GetManagerTokenAsync();
        var waveId = await TaoDotChoManagerAsync(token);
        var startDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(1));
        var start = new DateTimeOffset(startDate.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(7));
        var task = new { waveId, taskType = type, targetQty = 3, startDate, deadline = start.AddDays(duration), description = type };
        var key = type.ToLowerInvariant();
        var payload = new Dictionary<string, object>
        {
            [key] = task,
            ["review"] = task with { taskType = "Review" },
            ["days"] = new { review = 0 }
        };
        var url = "/api/tasks/" + route;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostAsync(url, payload, token)).StatusCode);
        payload["days"] = new { };
        payload[key] = task with { startDate = DateOnly.MinValue };
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await PostAsync(url, payload, token)).StatusCode);
        payload[key] = task;
        var response = await PostAsync(url, payload, token);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var result = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var id = result.RootElement.GetProperty(key).GetProperty("summary").GetProperty("taskId").GetInt64();
        var detail = await GetAsync($"/api/tasks/{id}/coordination", token);
        using var page = JsonDocument.Parse(await detail.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var schedule = page.RootElement.GetProperty(key + "Schedule");
        Assert.Equal(start.AddDays(7), schedule.GetProperty(type == "Recording" ? "recordingUntil" : "writeUntil").GetDateTimeOffset());
        Assert.Equal(start.AddDays(duration), schedule.GetProperty(type == "Recording" ? "reserveUntil" : "reviewUntil").GetDateTimeOffset());
    }

    [Fact]
    public async Task ManagerCanScheduleButSpeakerCannotAdvanceAndStaleVersionConflicts()
    {
        var token = await GetManagerTokenAsync();
        var waveId = await TaoDotChoManagerAsync(token);
        var now = DateTimeOffset.UtcNow;
        var result = await PostAsync("/api/tasks", new
        {
            waveId,
            taskType = "Recording",
            description = "Coordination test",
            targetQty = 3,
            startDate = DateOnly.FromDateTime(now.UtcDateTime),
            deadline = now.AddDays(10)
        }, token);
        Assert.Equal(HttpStatusCode.Created, result.StatusCode);
        using var json = JsonDocument.Parse(await result.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var path = "/api/tasks/" + json.RootElement.GetProperty("summary").GetProperty("taskId").GetInt64();
        var schedule = await PutAsync(path + "/recording-schedule", new
        {
            recordingUntil = now.AddDays(2),
            reviewUntil = now.AddDays(4),
            retakeUntil = now.AddDays(6),
            finalReviewUntil = now.AddDays(8),
            reserveUntil = now.AddDays(10)
        }, token);
        Assert.Equal(HttpStatusCode.OK, schedule.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(path + "/coordination", token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(path + "/reports", token)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(path + "/reports", await GetSpeakerTokenAsync())).StatusCode);
        var change = new { expectedStage = "Review", version = 0, requestId = "stale-reviewers",
            scope = "stage", reviewers = new[] { new { userId = 1 } } };
        Assert.Equal(HttpStatusCode.Forbidden, (await PutAsync(path + "/coordination/reviewers",
            change, await GetSpeakerTokenAsync())).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await PutAsync(path + "/coordination/reviewers", change, token)).StatusCode);
        var invalidChild = await PostAsync(path + "/children", new
        {
            kind = "Retake", assignments = new object?[] { null }, deadline = now.AddDays(6), requestId = "null-entry"
        }, token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalidChild.StatusCode);
        Assert.Contains("Danh sách phân công có phần tử trống",
            await invalidChild.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var command = new { expectedStage = "Recording", version = 0, requestId = "old" };
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(path + "/advance", command, await GetSpeakerTokenAsync())).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(path + "/advance", command, token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(path + "/advance", command with { version = 1 }, token)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(path + "/advance",
            command with { version = 1, requestId = "stale" }, token)).StatusCode);
    }
}

[Collection("Database")]
[Trait("Category", "Integration")]
public class StageVisibilityApiTests : IntegrationTestBase
{
    private readonly DatabaseFixture fixture;

    public StageVisibilityApiTests(DatabaseFixture fixture) : base(fixture) => this.fixture = fixture;

    [Fact]
    public async Task SupplementSplitRollsBackAndShortCloseIsGuardedAndReplayable()
    {
        var ct = TestContext.Current.CancellationToken;
        var manager = await CreateUserAsync(NewUniqueEmail("split-manager"), RoleName.TaskManager);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var wave = await CreateWaveAsync($"Split {Guid.NewGuid():N}", 10, today.AddDays(-1), today.AddDays(10), manager.UserId);
        wave.AssignedTo = manager.UserId;
        await Db.SaveChangesAsync(ct);
        var root = await CreateTaskAsync(wave.WaveId, TaskType.Contribution, 1, manager.UserId);
        root.CoordinationStage = "Review";
        root.WriteUntil = DateTimeOffset.UtcNow.AddHours(-1);
        root.ReviewUntil = root.Deadline = DateTimeOffset.UtcNow.AddDays(2);
        await Db.SaveChangesAsync(ct);
        await CommitTestTransactionAsync();
        using var client = fixture.CreateClientWithAuth(await fixture.GetAccessTokenAsync(manager.Email));
        var url = $"/api/tasks/{root.TaskId}";
        var part = new { kind = "Supplement", assignment = new { userId = SpeakerUserId, targetQty = 1 },
            deadline = DateTimeOffset.UtcNow.AddDays(1) };
        var split = new { splits = new[] { part, part }, requestId = "overflow", root.Version };
        var rejected = await client.PostAsJsonAsync(url + "/children/split", split, ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        Assert.False(await Db.WorkTasks.AnyAsync(t => t.ParentTaskId == root.TaskId, ct));
        var close = new { expectedStage = "Review", root.Version, requestId = "finish", reason = "Deadline" };
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(url + "/close-short",
            close with { Version = root.Version + 1 }, ct)).StatusCode);
        for (var i = 0; i < 2; i++)
        {
            var response = await client.PostAsJsonAsync(url + "/close-short", close, ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var result = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            Assert.Equal(1, result.GetProperty("progress").GetProperty("missingQty").GetInt32());
            Assert.Equal("Finished", result.GetProperty("stage").GetString());
        }
        Assert.Equal(1, await Db.CoordinationEvents.CountAsync(e => e.TaskId == root.TaskId, ct));
    }

    [Theory]
    [InlineData(TaskType.Recording)]
    [InlineData(TaskType.Contribution)]
    public async Task OnlyCurrentAssignmentsAppearUntilFinished(TaskType type)
    {
        var ct = TestContext.Current.CancellationToken;
        var speakerUser = await CreateUserAsync(NewUniqueEmail("stage-speaker"), RoleName.Speaker);
        var reviewerUser = await CreateUserAsync(NewUniqueEmail("stage-reviewer"), RoleName.Reviewer);
        // Committed assignments must never affect the shared test wave.
        var manager = await CreateUserAsync(NewUniqueEmail("stage-manager"), RoleName.TaskManager);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var wave = await CreateWaveAsync($"Visibility {Guid.NewGuid():N}", 100,
            today.AddDays(-1), today.AddDays(10), manager.UserId);
        wave.AssignedTo = manager.UserId;
        await Db.SaveChangesAsync(ct);
        var root = await CreateTaskAsync(wave.WaveId, type, 2, manager.UserId);
        var tasks = new Dictionary<long, string>();
        var reviews = new Dictionary<long, string>();
        string[] kinds = type == TaskType.Recording ? ["Recording", "Retake", "Reserve"] : ["Contribution", "Supplement"];
        foreach (var kind in kinds)
        {
            var source = root;
            if (kind != kinds[0])
            {
                source = await CreateTaskAsync(wave.WaveId, type, 2, manager.UserId);
                source.ParentTaskId = root.TaskId;
                source.ChildKind = kind;
            }
            var review = await CreateTaskAsync(wave.WaveId, TaskType.Review, 2, manager.UserId);
            if (type == TaskType.Recording) review.RecordingTaskId = source.TaskId;
            else review.ContributionTaskId = source.TaskId;
            source.Assignments.Add(new() { UserId = speakerUser.UserId, TargetQty = 2,
                AssignedAt = DateTimeOffset.UtcNow, AssignmentStatus = AssignmentStatus.Active });
            review.Assignments.Add(new() { UserId = reviewerUser.UserId, TargetQty = 2,
                AssignedAt = DateTimeOffset.UtcNow, AssignmentStatus = AssignmentStatus.Active });
            tasks.Add(source.TaskId, kind == "Supplement" ? "Review" : kind);
            reviews.Add(review.TaskId, kind is "Retake" or "Reserve" ? kind : "Review");
        }

        // The HTTP clients read through separate database connections.
        await Db.SaveChangesAsync(ct);
        await CommitTestTransactionAsync();
        using var speaker = fixture.CreateClientWithAuth(await fixture.GetAccessTokenAsync(speakerUser.Email));
        using var reviewer = fixture.CreateClientWithAuth(await fixture.GetAccessTokenAsync(reviewerUser.Email));
        string[] stages = type == TaskType.Recording
            ? ["Recording", "Review", "Retake", "Reserve", "Finished"]
            : ["Contribution", "Review", "Finished"];
        foreach (var stage in stages)
        {
            root.CoordinationStage = stage;
            await Db.SaveChangesAsync(ct);
            using var progress = JsonDocument.Parse(await speaker.GetStringAsync("/api/speaker/progress", ct));
            using var queue = JsonDocument.Parse(await reviewer.GetStringAsync("/api/reviewer/tasks", ct));
            Check(progress.RootElement.GetProperty("activeTasks"), tasks, stage);
            Check(queue.RootElement, reviews, stage);
        }

        static void Check(JsonElement list, Dictionary<long, string> expected, string stage)
        {
            var ids = list.EnumerateArray().Select(t => t.GetProperty("taskId").GetInt64()).ToHashSet();
            foreach (var (id, visibleStage) in expected)
                Assert.Equal(visibleStage == stage, ids.Contains(id));
        }
    }
}
