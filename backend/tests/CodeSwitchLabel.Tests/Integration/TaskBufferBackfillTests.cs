using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeSwitchLabel.Tests.Integration;

[Collection("Database")]
[Trait("Category", "Integration")]
public sealed class TaskBufferBackfillTests(DatabaseFixture fixture) : IntegrationTestBase(fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PermanentDiscard_UsesWaveReserveOnlyWhileRecordingPossible(bool finalReview)
    {
        var ct = TestContext.Current.CancellationToken;
        var task = await CreateTaskAsync(WaveId, TaskType.Recording, 1, ManagerUserId);
        var reserve = await CreateValidatedScriptAsync("[vi]Đang [en]debug [vi]ứng dụng.",
            "[vi]Đang gỡ lỗi ứng dụng.", "ItTechnology", AdminUserId);
        reserve.WaveId = WaveId;
        if (finalReview)
        {
            var now = DateTimeOffset.UtcNow;
            task.RecordingUntil = now.AddDays(-2);
            task.ReviewUntil = now.AddDays(-1);
            task.RetakeUntil = now;
            task.FinalReviewUntil = now.AddDays(1);
        }
        await Db.SaveChangesAsync(ct);
        await Tasks.ReplaceDiscardedAsync(task.TaskId, SpeakerUserId, ct);
        if (finalReview)
        {
            Assert.False(await Db.TaskScripts.AnyAsync(x => x.TaskId == task.TaskId, ct));
            return;
        }
        var item = await Db.TaskScripts.AsNoTracking().SingleAsync(x => x.TaskId == task.TaskId, ct);
        Assert.Equal(reserve.ScriptId, item.ScriptId);
        Assert.Equal(SpeakerUserId, item.AssigneeUserId);
        Assert.Equal(TaskScriptStatus.Pending, item.Status);
    }

    [Fact]
    public async Task BackfillTakesOldestValidatedWaveScript()
    {
        var ct = TestContext.Current.CancellationToken;
        var task = await CreateTaskAsync(WaveId, TaskType.Recording, 2, ManagerUserId);
        var first = await CreateValidatedScriptAsync(
            "[vi]Đang [en]cache [vi]dữ liệu.", "[vi]Đang lưu bộ nhớ đệm dữ liệu.",
            "ItTechnology", AdminUserId);
        var second = await CreateValidatedScriptAsync(
            "[vi]Đang [en]debug [vi]ứng dụng.", "[vi]Đang gỡ lỗi ứng dụng.",
            "ItTechnology", AdminUserId);
        first.WaveId = WaveId;
        second.WaveId = WaveId;
        await Db.SaveChangesAsync(ct);

        Assert.Equal(1, await Tasks.BackfillFromWaveBufferAsync(task.TaskId, 1, ct));
        var added = await Db.TaskScripts.AsNoTracking().SingleAsync(x => x.TaskId == task.TaskId, ct);
        Assert.Equal(first.ScriptId, added.ScriptId);
    }
}
