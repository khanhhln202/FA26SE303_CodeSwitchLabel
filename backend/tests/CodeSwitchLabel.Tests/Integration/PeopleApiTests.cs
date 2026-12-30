using System.Net;
using System.Net.Http.Json;
using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CodeSwitchLabel.Tests.Integration;

[Collection("Database")]
[Trait("Category", "Integration")]
public class PeopleApiTests(DatabaseFixture fixture) : ApiTestBase(fixture)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public async Task RejectsInvalidRolesAndNonManagers()
    {
        var token = await GetManagerTokenAsync();
        const string url = "/api/tasks/people";
        Assert.Equal(HttpStatusCode.BadRequest, (await GetAsync(url, token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await GetAsync(url + "?role=Admin", token)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(url + "?role=Speaker", await GetSpeakerTokenAsync())).StatusCode);
    }

    [Theory]
    [InlineData("Reviewer", "Review")]
    [InlineData("Speaker", "Recording")]
    public async Task GlobalCountsMatchPickerAndHideOtherTasks(string role, string type)
    {
        var ct = TestContext.Current.CancellationToken;
        var manager = await GetManagerTokenAsync();
        var admin = await GetAdminTokenAsync();
        var user = await LayUserIdAsync(role == "Reviewer" ? await GetReviewerTokenAsync() : await GetSpeakerTokenAsync());
        using var scope = Fixture.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeSwitchLabelDbContext>();
        var hidden = new WorkTask
        {
            CreatedBy = await LayUserIdAsync(admin), Domain = "ItTechnology", Description = Guid.NewGuid().ToString(),
            TaskType = Enum.Parse<TaskType>(type), Status = WorkTaskStatus.InProgress,
            TargetQty = 5, CreatedAt = DateTimeOffset.UtcNow, Deadline = DateTimeOffset.UtcNow.AddDays(2)
        };
        hidden.Assignments.Add(new TaskAssignment { UserId = user, TargetQty = 5,
            AssignedAt = DateTimeOffset.UtcNow, AssignmentStatus = AssignmentStatus.Active });
        db.WorkTasks.Add(hidden);
        await db.SaveChangesAsync(ct);
        async Task<TaskPersonDto> Read(string token)
        {
            var response = await GetAsync("/api/tasks/people?role=" + role, token);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(ct));
            var people = await response.Content.ReadFromJsonAsync<TaskPersonDto[]>(Json, ct);
            return Assert.Single(people!, p => p.UserId == user);
        }
        var mine = await Read(manager);
        var all = await Read(admin);
        Assert.DoesNotContain(mine.Tasks, t => t.TaskId == hidden.TaskId || t.TaskName == hidden.Description);
        var busy = role == "Speaker" ? 1 : 0; // The standalone review has no queued items.
        Assert.Contains(all.Tasks, t => t.TaskId == hidden.TaskId &&
            t.State == (busy == 1 ? "doing" : "waiting") && t.Target == 5);
        Assert.Equal((all.Doing, all.Waiting), (mine.Doing, mine.Waiting));
        var picker = await GetAsync("/api/tasks/assignable-users?taskType=" + type, manager);
        var users = await picker.Content.ReadFromJsonAsync<AssignableUserDto[]>(Json, ct);
        var candidate = Assert.Single(users!, p => p.UserId == user);
        Assert.Equal((mine.Doing, mine.Waiting), (candidate.Doing, candidate.Waiting));
        hidden.Assignments.Single().AssignmentStatus = AssignmentStatus.Completed;
        await db.SaveChangesAsync(ct);
        var waiting = await Read(manager);
        Assert.Equal((mine.Doing - busy, mine.Waiting + busy), (waiting.Doing, waiting.Waiting));
        hidden.Status = WorkTaskStatus.Completed;
        await db.SaveChangesAsync(ct);
        Assert.Equal(waiting.Waiting - 1, (await Read(manager)).Waiting);
    }
}
