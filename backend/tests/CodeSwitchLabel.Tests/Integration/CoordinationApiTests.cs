using System.Net;
using System.Text.Json;
using CodeSwitchLabel.Tests.Infrastructure;

namespace CodeSwitchLabel.Tests.Integration;

[Collection("Database")]
[Trait("Category", "Integration")]
public class CoordinationApiTests(DatabaseFixture fixture) : ApiTestBase(fixture)
{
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
        var command = new { expectedStage = "Recording", version = 0, requestId = "old" };
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(path + "/advance", command, await GetSpeakerTokenAsync())).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(path + "/advance", command, token)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(path + "/advance", command with { version = 1 }, token)).StatusCode);
    }
}
