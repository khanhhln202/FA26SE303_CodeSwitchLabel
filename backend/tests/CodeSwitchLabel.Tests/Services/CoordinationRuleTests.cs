using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Services.WorkTasks;

namespace CodeSwitchLabel.Tests.Services;

[Trait("Category", "Unit")]
public class CoordinationRuleTests
{
    [Theory]
    [InlineData("Recording", "Review")]
    [InlineData("Review", "Retake")]
    [InlineData("Retake", "Reserve")]
    public void ManualAdvanceIgnoresIncompleteWork(string current, string expected)
    {
        var task = new WorkTask { TaskType = TaskType.Recording, CoordinationStage = current };
        var progress = new CoordinationTotals(10, 2, 1, 0, 1, 1, 10, 8, 0);
        Assert.Equal(expected, CoordinationRules.Next(task, progress));
        task.CoordinationStage = "Reserve";
        Assert.Throws<ConflictException>(() => CoordinationRules.Next(task, progress));
    }

    [Fact]
    public void LeapDayCountsAsAFullStageDay()
    {
        var ends = CoordinationRules.StageEnds(new DateOnly(2028, 2, 28), 1, 1);
        Assert.Equal(new DateTimeOffset(2028, 2, 28, 17, 0, 0, TimeSpan.Zero), ends[0]);
        Assert.Equal(ends[0].AddDays(1), ends[1]);
    }

    [Fact]
    public void FiveDeadlinesAndOptimisticVersion()
    {
        var t = new WorkTask { TaskType = TaskType.Recording, Status = WorkTaskStatus.InProgress };
        var now = DateTimeOffset.UtcNow;
        var plan = new RecordingSchedule(now.AddDays(7), now.AddDays(14), now.AddDays(18), now.AddDays(21), now.AddDays(28), 0);
        CoordinationRules.SetRecording(t, plan, now);
        Assert.Equal(t.ReserveUntil, t.Deadline);
        Assert.Equal("Recording", t.CoordinationStage);
        Assert.Throws<ConflictException>(() => CoordinationRules.SetRecording(t, plan, now));
        Assert.Throws<UnprocessableException>(() => CoordinationRules.SetRecording(t, plan with
        {
            Version = 1,
            RecordingUntil = now.AddDays(8)
        }, now.AddDays(7)));
    }

    [Fact]
    public void ContributionRequiresAllSubmittedAndReviewed()
    {
        var p = new CoordinationTotals(100, 100, 100, 90, 10, 0, 0, 0, 0);
        Assert.True(CoordinationRules.Complete(TaskType.Contribution, p));
        Assert.False(CoordinationRules.Complete(TaskType.Contribution, p with { PendingReview = 1, Reviewed = 99 }));
        Assert.False(CoordinationRules.Complete(TaskType.Contribution, p with { Submitted = 80, Reviewed = 80 }));
        Assert.False(CoordinationRules.Complete(TaskType.Recording, p));
    }

    [Fact]
    public void DeadlineDoesNotApproveLateItems()
    {
        var t = new WorkTask { TaskType = TaskType.Recording, CoordinationStage = "Review" };
        var p = new CoordinationTotals(600, 600, 550, 550, 0, 50, 50, 0, 40);
        Assert.Equal("Retake", CoordinationRules.Next(t, p));
        t.CoordinationStage = "Retake";
        Assert.Equal("Reserve", CoordinationRules.Next(t, p));
        t.CoordinationStage = "Reserve";
        Assert.Throws<ConflictException>(() => CoordinationRules.Next(t, p));
    }
}
