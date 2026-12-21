using System.Net;
using System.Text.Json;
using CodeSwitchLabel.Tests.Infrastructure;

namespace CodeSwitchLabel.Tests.Integration;

[Collection("Database")]
[Trait("Category", "Integration")]
public class CoordinationApiTests(DatabaseFixture fixture) : ApiTestBase(fixture)
{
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
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(path + "/advance", command with { version = 1 }, token)).StatusCode);
    }
}
