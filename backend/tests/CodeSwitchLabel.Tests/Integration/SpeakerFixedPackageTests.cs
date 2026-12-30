using CodeSwitchLabel.Repositories.Storage;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Json;
using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeSwitchLabel.Tests.Integration;

/// <summary>
/// Gói câu cố định của Speaker (bỏ hàng đợi ghi âm): danh sách kèm trạng thái từng câu,
/// bỏ qua, gắn cờ báo lỗi và thu lại bản cũ bất kỳ lúc nào.
/// </summary>
[Collection("Database")]
[Trait("Category", "Integration")]
public sealed class SpeakerFixedPackageTests : IntegrationTestBase
{
    private readonly DatabaseFixture _api;

    public SpeakerFixedPackageTests(DatabaseFixture fixture) : base(fixture) => _api = fixture;

    private async Task<(WorkTask Task, AppUser Speaker, List<Script> Scripts)> TaoGoiAsync(
        int soMuc, string nhan, CancellationToken ct)
    {
        var wave = await CreateWaveAsync(
            $"Đợt {nhan} {Guid.NewGuid():N}", 2000,
            DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)),
            DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30)), ManagerUserId, WaveStatus.Open);
        wave.AssignedTo = ManagerUserId;
        await Db.SaveChangesAsync(ct);

        var task = await CreateTaskAsync(
            wave.WaveId, TaskType.Recording, soMuc, ManagerUserId,
            DateTimeOffset.UtcNow.AddDays(10));
        var speaker = await CreateUserAsync($"sp-{nhan}-{Guid.NewGuid():N}@test.local", RoleName.Speaker);

        Db.TaskAssignments.Add(new TaskAssignment
        {
            TaskId = task.TaskId,
            UserId = speaker.UserId,
            AssignmentStatus = AssignmentStatus.Active,
            AssignedAt = DateTimeOffset.UtcNow,
            TargetQty = soMuc
        });

        var scripts = new List<Script>();
        for (var i = 0; i < soMuc; i++)
        {
            var uid = Guid.NewGuid().ToString("N")[..6];
            var englishWord = $"{nhan}{i}{uid}";
            var script = await CreateValidatedScriptAsync(
                $"[vi]Em [en]{englishWord} [vi]nhé",
                $"[vi]Em {nhan} {i} nhé",
                "ItTechnology", speaker.UserId);
            scripts.Add(script);
            Db.ScriptWords.Add(new ScriptWord
            {
                ScriptId = script.ScriptId,
                WordPosition = 1,
                EnWord = englishWord,
                ViWord = nhan
            });

            Db.TaskScripts.Add(new TaskScript
            {
                TaskId = task.TaskId,
                ScriptId = script.ScriptId,
                AssigneeUserId = speaker.UserId,
                Status = TaskScriptStatus.Pending,
                IncludedAt = DateTimeOffset.UtcNow.AddSeconds(i)
            });
        }

        await Db.SaveChangesAsync(ct);
        return (task, speaker, scripts);
    }

    private async Task<UploadRecordingResult> NopAsync(
        AppUser speaker, string scriptId, long taskId, CancellationToken ct)
    {
        using var audio = new MemoryStream([1, 2, 3, 4]);
        return await RecordingService.UploadAsync(new UploadRecordingCommand(
            speaker.UserId, scriptId, SentenceVariant.CodeSwitching, taskId,
            audio, "take.wav", audio.Length), ct);
    }

    [Fact]
    public async Task Upload_RechecksScriptAfterStorageAndCleansUpOrphan()
    {
        var ct = TestContext.Current.CancellationToken;
        var (task, speaker, scripts) = await TaoGoiAsync(1, "recheck", ct);
        var script = scripts.Single();
        var storage = Mock.Get(Services.GetRequiredService<IObjectStorage>());
        storage.Setup(s => s.UploadAsync(It.IsAny<string>(), It.IsAny<string>(), "audio/wav", ct))
            .Returns(async () =>
            {
                script.Status = ScriptStatus.Deactivated;
                await Db.SaveChangesAsync(ct);
            });
        var error = await Assert.ThrowsAsync<ConflictException>(() => NopAsync(speaker, script.ScriptId, task.TaskId, ct));
        Assert.Equal("script_not_recordable", error.Code);
        Assert.False(await Db.Recordings.AnyAsync(r => r.ScriptId == script.ScriptId, ct));
        storage.Verify(s => s.DeleteAsync(It.IsAny<string>(), CancellationToken.None), Times.Once);
    }

    private Task<TaskScript> LoadItemAsync(long taskId, string scriptId, CancellationToken ct) =>
        Db.TaskScripts.FirstAsync(ts => ts.TaskId == taskId && ts.ScriptId == scriptId, ct);

    [Fact]
    public async Task ReopeningTwoReportsFillsOnlyMissingSlots()
    {
        var ct = TestContext.Current.CancellationToken;
        var (task, speaker, scripts) = await TaoGoiAsync(2, "reopen", ct);
        foreach (var script in scripts)
            (await LoadItemAsync(task.TaskId, script.ScriptId, ct)).Status = TaskScriptStatus.Reported;
        await Db.SaveChangesAsync(ct);
        async Task AddCandidate()
        {
            var script = await CreateValidatedScriptAsync($"[vi]Em [en]test {Guid.NewGuid():N} [vi]nhé",
                $"[vi]Em thử {Guid.NewGuid():N} nhé", "ItTechnology", ManagerUserId);
            script.WaveId = task.WaveId;
            await Db.SaveChangesAsync(ct);
        }
        async Task<SpeakerTaskScriptListDto> Open() =>
            await ScriptAssignmentService.GetPackageAsync(speaker.UserId, task.TaskId, ct);
        await AddCandidate();
        var partial = await Open();
        Assert.Single(partial.Items, i => i.Status == SpeakerScriptStatus.Pending);
        Assert.Equal(2, partial.Items.Count(i => i.Status == SpeakerScriptStatus.Reported));
        await AddCandidate();
        var full = await Open();
        Assert.Equal(4, full.Items.Count);
        Assert.Equal(2, full.Items.Count(i => i.Status == SpeakerScriptStatus.Pending));
        Assert.Equal(2, full.Items.Count(i => i.Status == SpeakerScriptStatus.Reported));
        Assert.Equal(full.Items.Select(i => i.TaskScriptId), (await Open()).Items.Select(i => i.TaskScriptId));
    }

    [Fact]
    public async Task DanhSachGoi_TraTrangThaiTungCauVaLocBuffer()
    {
        var ct = TestContext.Current.CancellationToken;
        var (task, speaker, scripts) = await TaoGoiAsync(6, "list", ct);

        // Câu 1 chưa thu; câu 2 đủ hai biến thể; câu 3 bỏ qua; câu 4 báo lỗi; câu 5 và 6 dự phòng.
        var items = await Db.TaskScripts
            .Where(ts => ts.TaskId == task.TaskId)
            .ToDictionaryAsync(ts => ts.ScriptId, ct);

        await CreateRecordingAsync(scripts[1].ScriptId, speaker.UserId, SentenceVariant.CodeSwitching);
        await CreateRecordingAsync(scripts[1].ScriptId, speaker.UserId, SentenceVariant.PureVietnamese);

        items[scripts[2].ScriptId].Status = TaskScriptStatus.Skipped;
        items[scripts[3].ScriptId].Status = TaskScriptStatus.Reported;
        items[scripts[4].ScriptId].Status = TaskScriptStatus.Buffer;
        items[scripts[5].ScriptId].Status = TaskScriptStatus.Buffer;
        await Db.SaveChangesAsync(ct);

        var list = await ScriptAssignmentService.GetPackageAsync(speaker.UserId, task.TaskId, ct);

        // Chỉ một câu dự phòng thay cho lượt báo lỗi, câu dư vẫn ẩn.
        Assert.Equal(5, list.Items.Count);

        var pending = Assert.Single(list.Items, i => i.ScriptId == scripts[0].ScriptId);
        Assert.Equal(SpeakerScriptStatus.Pending, pending.Status);
        Assert.All(pending.Variants, v => Assert.Null(v.RecordingId));

        var recorded = Assert.Single(list.Items, i => i.ScriptId == scripts[1].ScriptId);
        Assert.Equal(SpeakerScriptStatus.Recorded, recorded.Status);
        Assert.Equal(2, recorded.Variants.Count(v => v.RecordingId is not null));
        Assert.All(recorded.Variants,
            v => Assert.Equal(RecordingStatus.PendingReview, v.Status));

        Assert.Equal(SpeakerScriptStatus.Skipped,
            Assert.Single(list.Items, i => i.ScriptId == scripts[2].ScriptId).Status);
        Assert.Equal(SpeakerScriptStatus.Reported,
            Assert.Single(list.Items, i => i.ScriptId == scripts[3].ScriptId).Status);
        var replacement = Assert.Single(list.Items, i =>
            i.ScriptId == scripts[4].ScriptId || i.ScriptId == scripts[5].ScriptId);
        Assert.Equal(SpeakerScriptStatus.Pending, replacement.Status);
        var slot = items[scripts[3].ScriptId];
        Assert.True(await Db.TaskScripts.AnyAsync(i => i.TaskScriptId == slot.TaskScriptId &&
            i.Status == TaskScriptStatus.Reported, ct));
        Assert.True(await Db.TaskScripts.AnyAsync(i => i.TaskScriptId == replacement.TaskScriptId &&
            i.RootTaskScriptId == slot.TaskScriptId, ct));

        // Người ngoài task không đọc được gói.
        var outsider = await CreateUserAsync($"sp-out-{Guid.NewGuid():N}@test.local", RoleName.Speaker);
        var loi = await Assert.ThrowsAsync<ForbiddenException>(
            () => ScriptAssignmentService.GetPackageAsync(outsider.UserId, task.TaskId, ct));
        Assert.Equal("task_not_recordable", loi.Code);
    }

    [Fact]
    public async Task BoQua_CauVanNamTrongGoiVaKhongTraSangNguoiKhac()
    {
        var ct = TestContext.Current.CancellationToken;
        var (task, speaker, scripts) = await TaoGoiAsync(2, "skip", ct);

        // Bỏ qua câu thứ hai: câu kế tiếp là câu thứ nhất.
        var next = await ScriptAssignmentService.SkipAsync(
            speaker.UserId, scripts[1].ScriptId, task.TaskId, ct);
        Assert.Equal(scripts[0].ScriptId, next?.ScriptId);

        var skipped = await LoadItemAsync(task.TaskId, scripts[1].ScriptId, ct);
        Assert.Equal(TaskScriptStatus.Skipped, skipped.Status);

        // Bỏ qua lần nữa vẫn idempotent — câu không rời gói.
        var again = await ScriptAssignmentService.SkipAsync(
            speaker.UserId, scripts[1].ScriptId, task.TaskId, ct);
        Assert.Equal(scripts[0].ScriptId, again?.ScriptId);

        var list = await ScriptAssignmentService.GetPackageAsync(speaker.UserId, task.TaskId, ct);
        Assert.Equal(SpeakerScriptStatus.Skipped,
            Assert.Single(list.Items, i => i.ScriptId == scripts[1].ScriptId).Status);

        // Đã đủ hai bản active thì không bỏ qua được nữa.
        await CreateRecordingAsync(scripts[1].ScriptId, speaker.UserId, SentenceVariant.CodeSwitching);
        await CreateRecordingAsync(scripts[1].ScriptId, speaker.UserId, SentenceVariant.PureVietnamese);
        await Db.SaveChangesAsync(ct);

        var loi = await Assert.ThrowsAsync<ConflictException>(
            () => ScriptAssignmentService.SkipAsync(
                speaker.UserId, scripts[1].ScriptId, task.TaskId, ct));
        Assert.Equal("item_already_recorded", loi.Code);

        // Speaker khác không được chạm vào gói này.
        var outsider = await CreateUserAsync($"sp-out-{Guid.NewGuid():N}@test.local", RoleName.Speaker);
        var cam = await Assert.ThrowsAsync<ForbiddenException>(
            () => ScriptAssignmentService.SkipAsync(
                outsider.UserId, scripts[0].ScriptId, task.TaskId, ct));
        Assert.Equal("task_not_recordable", cam.Code);
    }

    [Theory]
    [InlineData("otherTask")]
    [InlineData("unassigned")]
    [InlineData("otherSpeaker")]
    public async Task UploadVaReport_ChiNhanCauDaGhimTrongDungGoi(string scenario)
    {
        var ct = TestContext.Current.CancellationToken;
        var (task, speaker, scripts) = await TaoGoiAsync(1, "ownership", ct);
        var scriptId = scripts[0].ScriptId;
        var requestedTaskId = task.TaskId;
        var item = await LoadItemAsync(task.TaskId, scriptId, ct);
        if (scenario == "otherTask")
        {
            var otherTask = await CreateTaskAsync(task.WaveId!.Value, TaskType.Recording, 1, ManagerUserId);
            requestedTaskId = otherTask.TaskId;
            Db.TaskAssignments.Add(new TaskAssignment
            {
                TaskId = requestedTaskId,
                UserId = speaker.UserId,
                AssignmentStatus = AssignmentStatus.Active,
                AssignedAt = DateTimeOffset.UtcNow,
                TargetQty = 1
            });
        }
        else
        {
            item.AssigneeUserId = scenario == "otherSpeaker" ? SpeakerUserId : null;
        }
        await Db.SaveChangesAsync(ct);

        Assert.Empty((await ScriptAssignmentService.GetPackageAsync(speaker.UserId, requestedTaskId, ct)).Items);
        Assert.Null(await ScriptAssignmentService.GetNextAsync(speaker.UserId, requestedTaskId, ct: ct));

        var upload = await Assert.ThrowsAsync<ForbiddenException>(
            () => NopAsync(speaker, scriptId, requestedTaskId, ct));
        Assert.Equal("task_not_recordable", upload.Code);
        Assert.Equal(scenario == "otherTask" ? task.TaskId : (long?)null,
            await Recordings.FindOwnTaskContainingScriptAsync(speaker.UserId, scriptId, ct));

        var report = await Assert.ThrowsAsync<ConflictException>(() => ProposalService.CreateUnifiedAsync(
            new ContributeOrReportRequest("report", null, null, null, null,
                requestedTaskId, scriptId, "spelling", null), speaker.UserId, ct));
        Assert.Equal("report_task_item_not_found", report.Code);
        Assert.Equal(TaskScriptStatus.Pending, item.Status);
    }

    [Fact]
    public async Task ThuLai_BanCuBiThay_BanMoiChoDuyet()
    {
        var ct = TestContext.Current.CancellationToken;
        var (task, speaker, scripts) = await TaoGoiAsync(1, "retake", ct);
        var scriptId = scripts[0].ScriptId;

        var first = await NopAsync(speaker, scriptId, task.TaskId, ct);
        Assert.Equal(RecordingStatus.PendingReview, first.Recording.Status);

        // Giả lập cặp câu đã hoàn thành rồi Speaker thu lại biến thể CS.
        var item = await LoadItemAsync(task.TaskId, scriptId, ct);
        item.Status = TaskScriptStatus.Completed;
        await Db.SaveChangesAsync(ct);

        var second = await NopAsync(speaker, scriptId, task.TaskId, ct);
        Assert.Equal(2, second.Take);
        Assert.Equal(RecordingStatus.PendingReview, second.Recording.Status);

        var old = await Db.Recordings.AsNoTracking()
            .FirstAsync(r => r.RecordingId == first.Recording.RecordingId, ct);
        Assert.Equal(RecordingStatus.Rejected, old.Status);
        Assert.NotNull(old.DiscardedAt);
        Assert.Equal(speaker.UserId, old.DiscardedBy);

        // Mục câu mở lại để vòng duyệt sau còn đánh completed.
        await Db.Entry(item).ReloadAsync(ct);
        Assert.Equal(TaskScriptStatus.Pending, item.Status);
    }

    [Fact]
    public async Task ThuLai_BanDaDuyet_TaskQuayVeInProgress()
    {
        var ct = TestContext.Current.CancellationToken;
        var (task, speaker, scripts) = await TaoGoiAsync(1, "approved", ct);
        var scriptId = scripts[0].ScriptId;

        var cs = await CreateRecordingAsync(scriptId, speaker.UserId, SentenceVariant.CodeSwitching);
        cs.Status = RecordingStatus.Approved;
        cs.TaskId = task.TaskId;

        var vi = await CreateRecordingAsync(scriptId, speaker.UserId, SentenceVariant.PureVietnamese);
        vi.Status = RecordingStatus.Approved;
        vi.TaskId = task.TaskId;

        var item = await LoadItemAsync(task.TaskId, scriptId, ct);
        item.Status = TaskScriptStatus.Completed;
        task.Status = WorkTaskStatus.Completed;
        await Db.SaveChangesAsync(ct);

        var retake = await NopAsync(speaker, scriptId, task.TaskId, ct);
        Assert.Equal(2, retake.Take);

        var old = await Db.Recordings.AsNoTracking()
            .FirstAsync(r => r.RecordingId == cs.RecordingId, ct);
        Assert.Equal(RecordingStatus.Rejected, old.Status);

        await Db.Entry(task).ReloadAsync(ct);
        Assert.Equal(WorkTaskStatus.InProgress, task.Status);

        await Db.Entry(item).ReloadAsync(ct);
        Assert.Equal(TaskScriptStatus.Pending, item.Status);

        var assignment = await Db.TaskAssignments.AsNoTracking()
            .SingleAsync(a => a.TaskId == task.TaskId && a.UserId == speaker.UserId, ct);
        Assert.Equal(AssignmentStatus.Active, assignment.AssignmentStatus);
    }

    [Fact]
    public async Task ThuLai_TruotQc_GiuBanCuDaDuyet()
    {
        var ct = TestContext.Current.CancellationToken;
        var (task, speaker, scripts) = await TaoGoiAsync(1, "retake-qc", ct);
        var scriptId = scripts[0].ScriptId;
        var old = await CreateRecordingAsync(scriptId, speaker.UserId, SentenceVariant.CodeSwitching);
        old.Status = RecordingStatus.Approved;
        old.TaskId = task.TaskId;
        var vietnamese = await CreateRecordingAsync(scriptId, speaker.UserId, SentenceVariant.PureVietnamese);
        vietnamese.Status = RecordingStatus.Approved;
        vietnamese.TaskId = task.TaskId;
        var item = await LoadItemAsync(task.TaskId, scriptId, ct);
        item.Status = TaskScriptStatus.Completed;
        task.Status = WorkTaskStatus.Completed;
        await Db.SaveChangesAsync(ct);
        await SystemConfigService.UpdateAsync(ConfigKeys.RecordingMinDurationSec, "6", AdminUserId, ct);

        var retake = await NopAsync(speaker, scriptId, task.TaskId, ct);

        Assert.Equal(RecordingStatus.QcFailed, retake.Recording.Status);
        await Db.Entry(old).ReloadAsync(ct);
        Assert.Equal(RecordingStatus.Approved, old.Status);
        Assert.Null(old.DiscardedAt);
        await Db.Entry(item).ReloadAsync(ct);
        Assert.Equal(TaskScriptStatus.Completed, item.Status);
        await Db.Entry(task).ReloadAsync(ct);
        Assert.Equal(WorkTaskStatus.Completed, task.Status);
    }

    [Fact]
    public async Task TienDo_ChiDemCapDuHaiBanHieuLuc()
    {
        var ct = TestContext.Current.CancellationToken;
        var (task, speaker, scripts) = await TaoGoiAsync(2, "pair-progress", ct);
        var complete = scripts[0].ScriptId;
        var partial = scripts[1].ScriptId;
        await NopAsync(speaker, complete, task.TaskId, ct);
        await NopAsync(speaker, partial, task.TaskId, ct);
        var vietnamese = await CreateRecordingAsync(complete, speaker.UserId, SentenceVariant.PureVietnamese);
        vietnamese.TaskId = task.TaskId;
        await Db.SaveChangesAsync(ct);

        await NopAsync(speaker, complete, task.TaskId, ct);

        var progress = await TaskService.GetSpeakerProgressAsync(speaker.UserId, ct);
        Assert.Equal(1, Assert.Single(progress.ActiveTasks).MyProgress.Submitted);

        var last = await CreateRecordingAsync(partial, speaker.UserId, SentenceVariant.PureVietnamese);
        last.TaskId = task.TaskId;
        await Db.SaveChangesAsync(ct);
        var atQuota = Assert.Single((await TaskService.GetSpeakerProgressAsync(speaker.UserId, ct)).ActiveTasks);
        Assert.Equal(task.TaskId, atQuota.TaskId);
        Assert.Equal(2, atQuota.MyProgress.Submitted);
    }

    [Fact]
    public async Task CoPhatAm_ChiHienTrongGoiCuaNguoiGanVaKhongChanThu()
    {
        var ct = TestContext.Current.CancellationToken;
        var (task, speaker, scripts) = await TaoGoiAsync(1, "pronunciation", ct);
        var scriptId = scripts[0].ScriptId;
        var other = await CreateUserAsync($"sp-flag-{Guid.NewGuid():N}@test.local", RoleName.Speaker);
        Db.TaskAssignments.Add(new TaskAssignment
        {
            TaskId = task.TaskId,
            UserId = other.UserId,
            AssignmentStatus = AssignmentStatus.Active,
            AssignedAt = DateTimeOffset.UtcNow,
            TargetQty = 1
        });
        Db.TaskScripts.Add(new TaskScript
        {
            TaskId = task.TaskId,
            ScriptId = scriptId,
            AssigneeUserId = other.UserId,
            Status = TaskScriptStatus.Pending,
            IncludedAt = DateTimeOffset.UtcNow
        });
        await Db.SaveChangesAsync(ct);
        await CommitTestTransactionAsync();

        using var client = _api.CreateClientWithAuth(await _api.GetAccessTokenAsync(speaker.Email));
        using var outsider = _api.CreateClientWithAuth(await _api.GetSpeakerTokenAsync());
        var path = $"/api/speaker/tasks/{task.TaskId}/scripts/{scriptId}/pronunciation-flag";
        using var denied = await outsider.PutAsJsonAsync(path, true, ct);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var flagged = await client.PutAsJsonAsync(path, true, ct);
        Assert.Equal(HttpStatusCode.NoContent, flagged.StatusCode);

        var mine = await ScriptAssignmentService.GetPackageAsync(speaker.UserId, task.TaskId, ct);
        var theirs = await ScriptAssignmentService.GetPackageAsync(other.UserId, task.TaskId, ct);
        Assert.True(Assert.Single(mine.Items).PronunciationFlagged);
        Assert.False(Assert.Single(theirs.Items).PronunciationFlagged);
        Assert.Equal(scriptId, (await ScriptAssignmentService.GetNextAsync(speaker.UserId, task.TaskId, ct: ct))?.ScriptId);
        Assert.True((await NopAsync(other, scriptId, task.TaskId, ct)).QcPassed);

        using var cleared = await client.PutAsJsonAsync(path, false, ct);
        Assert.Equal(HttpStatusCode.NoContent, cleared.StatusCode);
        Assert.False(Assert.Single((await ScriptAssignmentService.GetPackageAsync(speaker.UserId, task.TaskId, ct)).Items)
            .PronunciationFlagged);
    }

    [Fact]
    public async Task ThuLai_BanTrongDatasetDaPhatHanh_BiChan()
    {
        var ct = TestContext.Current.CancellationToken;
        var (task, speaker, scripts) = await TaoGoiAsync(1, "locked", ct);
        var scriptId = scripts[0].ScriptId;

        var approved = await CreateRecordingAsync(scriptId, speaker.UserId, SentenceVariant.CodeSwitching);
        approved.Status = RecordingStatus.Approved;
        approved.TaskId = task.TaskId;

        var dataset = new Dataset
        {
            DatasetName = $"Dataset khoá {Guid.NewGuid():N}",
            Version = "v1",
            Status = DatasetStatus.Draft,
            RecordingCount = 1,
            CreatedAt = DateTimeOffset.UtcNow
        };
        Db.Datasets.Add(dataset);
        await Db.SaveChangesAsync(ct);

        Db.DatasetRecordings.Add(new DatasetRecording
        {
            DatasetId = dataset.DatasetId,
            RecordingId = approved.RecordingId,
            IncludedAt = DateTimeOffset.UtcNow
        });
        await Db.SaveChangesAsync(ct);

        // Phát hành sau khi gắn bản ghi: dataset released là bất biến.
        dataset.Status = DatasetStatus.Released;
        dataset.ReleasedBy = ManagerUserId;
        dataset.ReleasedAt = DateTimeOffset.UtcNow;
        dataset.FileKey = $"datasets/{Guid.NewGuid():N}.json";
        dataset.FileFormat = DatasetFileFormat.Json;
        await Db.SaveChangesAsync(ct);

        var loi = await Assert.ThrowsAsync<ConflictException>(
            () => NopAsync(speaker, scriptId, task.TaskId, ct));
        Assert.Equal("recording_locked_in_dataset", loi.Code);

        // Không đổi dữ liệu: bản cũ vẫn approved, không sinh take mới.
        var old = await Db.Recordings.AsNoTracking()
            .FirstAsync(r => r.RecordingId == approved.RecordingId, ct);
        Assert.Equal(RecordingStatus.Approved, old.Status);
        Assert.Equal(1, await Db.Recordings.CountAsync(
            r => r.ScriptId == scriptId && r.SpeakerId == speaker.UserId, ct));
    }

    [Fact]
    public async Task BaoLoi_TrenCauDaThu_ChoCauThayThe()
    {
        var ct = TestContext.Current.CancellationToken;
        var (task, speaker, scripts) = await TaoGoiAsync(1, "report", ct);
        var scriptId = scripts[0].ScriptId;

        await CreateRecordingAsync(scriptId, speaker.UserId, SentenceVariant.CodeSwitching);
        await Db.SaveChangesAsync(ct);

        var baoLoi = await ProposalService.CreateAsync(scriptId, speaker.UserId, new CreateProposalRequest
        {
            TaskId = task.TaskId,
            Kind = ProposalKind.Report,
            ErrorReasonCode = "spelling",
            Comment = "Gắn cờ câu đã thu"
        }, ct);

        var item = await LoadItemAsync(task.TaskId, scriptId, ct);
        Assert.Equal(TaskScriptStatus.Reported, item.Status);

        var list = await ScriptAssignmentService.GetPackageAsync(speaker.UserId, task.TaskId, ct);
        Assert.Equal(SpeakerScriptStatus.Reported,
            Assert.Single(list.Items, i => i.ScriptId == scriptId).Status);

        // Đang chờ Reviewer thì chưa bỏ qua được.
        var cam = await Assert.ThrowsAsync<ConflictException>(
            () => ScriptAssignmentService.SkipAsync(speaker.UserId, scriptId, task.TaskId, ct));
        Assert.Equal("item_reported", cam.Code);

        // Kết quả duyệt báo lỗi không giao lại câu cũ.
        var reviewTaskId = await CreateAssignedReviewTaskAsync();
        var ketQua = await ProposalService.ResolveAsync(baoLoi.ProposalId, ReviewerUserId,
            new ResolveProposalRequest
            {
                Decision = ProposalDecision.Rejected,
                Comment = "Câu đúng, không sửa.",
                ReviewTaskId = reviewTaskId
            }, ct);

        Assert.Equal(ProposalStatus.Rejected, ketQua.Status);

        await Db.Entry(item).ReloadAsync(ct);
        Assert.Equal(TaskScriptStatus.Reported, item.Status);

        var sau = await ScriptAssignmentService.GetPackageAsync(speaker.UserId, task.TaskId, ct);
        Assert.Equal(SpeakerScriptStatus.Reported,
            Assert.Single(sau.Items, i => i.ScriptId == scriptId).Status);
    }

    [Fact]
    public async Task ThemMuc_TaskThuAmCoReviewer_ChiGiaoChoSpeaker()
    {
        var ct = TestContext.Current.CancellationToken;
        var (task, speaker, _) = await TaoGoiAsync(1, "role", ct);
        var reviewer = await CreateUserAsync($"rv-{Guid.NewGuid():N}@test.local", RoleName.Reviewer);

        // Reviewer đứng trước trong lịch sử giao việc: nếu bị tính là người nhận,
        // mục mới sẽ rơi vào họ thay vì Speaker.
        var speakerAssignment = await Db.TaskAssignments.SingleAsync(
            a => a.TaskId == task.TaskId && a.UserId == speaker.UserId, ct);
        speakerAssignment.TargetQty = 2;
        task.TargetQty = 2;
        Db.TaskAssignments.Add(new TaskAssignment
        {
            TaskId = task.TaskId,
            UserId = reviewer.UserId,
            AssignmentStatus = AssignmentStatus.Active,
            AssignedAt = DateTimeOffset.UtcNow.AddMinutes(-5),
            TargetQty = 2
        });
        await Db.SaveChangesAsync(ct);

        var uid = Guid.NewGuid().ToString("N")[..6];
        var extra = await CreateValidatedScriptAsync(
            $"[vi]Em [en]role{uid} [vi]nhé", $"[vi]Em role {uid} nhé",
            "ItTechnology", speaker.UserId);

        await TaskService.AddItemsAsync(
            task.TaskId, new AddTaskItemsRequest { Ids = [extra.ScriptId] }, ct, ManagerUserId);

        var item = await Db.TaskScripts.AsNoTracking().SingleAsync(
            ts => ts.TaskId == task.TaskId && ts.ScriptId == extra.ScriptId, ct);
        Assert.Equal(speaker.UserId, item.AssigneeUserId);
        Assert.False(await Db.TaskScripts.AnyAsync(
            ts => ts.TaskId == task.TaskId && ts.AssigneeUserId == reviewer.UserId, ct));
    }

    [Fact]
    public async Task GoMucSkipped_KiemTraChiTieuVaKeoBufferLen()
    {
        var ct = TestContext.Current.CancellationToken;
        var (task, speaker, _) = await TaoGoiAsync(3, "remove-skip", ct);

        task.TargetQty = 2;
        var assignment = await Db.TaskAssignments.SingleAsync(
            a => a.TaskId == task.TaskId && a.UserId == speaker.UserId, ct);
        assignment.TargetQty = 2;

        var items = await Db.TaskScripts
            .Where(ts => ts.TaskId == task.TaskId)
            .OrderBy(ts => ts.IncludedAt)
            .ToListAsync(ct);
        items[0].Status = TaskScriptStatus.Skipped;
        items[2].Status = TaskScriptStatus.Buffer;
        await Db.SaveChangesAsync(ct);

        await TaskService.RemoveItemAsync(
            task.TaskId, items[0].TaskScriptId.ToString(), ct, ManagerUserId);

        var promoted = await Db.TaskScripts.AsNoTracking()
            .SingleAsync(ts => ts.TaskScriptId == items[2].TaskScriptId, ct);
        Assert.Equal(TaskScriptStatus.Pending, promoted.Status);
        Assert.Equal(speaker.UserId, promoted.AssigneeUserId);
    }

    [Fact]
    public async Task BaoLoi_TrenCapDaDuyet_DuyetReport_SuaNoiDungVaThuLai()
    {
        var ct = TestContext.Current.CancellationToken;
        var (task, speaker, scripts) = await TaoGoiAsync(1, "report-ok", ct);
        var scriptId = scripts[0].ScriptId;

        var cs = await CreateRecordingAsync(scriptId, speaker.UserId, SentenceVariant.CodeSwitching);
        cs.Status = RecordingStatus.Approved;
        cs.TaskId = task.TaskId;
        var vi = await CreateRecordingAsync(scriptId, speaker.UserId, SentenceVariant.PureVietnamese);
        vi.Status = RecordingStatus.Approved;
        vi.TaskId = task.TaskId;

        var item = await LoadItemAsync(task.TaskId, scriptId, ct);
        item.Status = TaskScriptStatus.Completed;
        await Db.SaveChangesAsync(ct);

        // Report trên cặp đã duyệt đạt phải tìm được mục Completed của task được chỉ định.
        var baoLoi = await ProposalService.CreateAsync(scriptId, speaker.UserId, new CreateProposalRequest
        {
            TaskId = task.TaskId,
            Kind = ProposalKind.Report,
            ErrorReasonCode = "mismatch",
            Comment = "Câu gốc sai nghĩa"
        }, ct);
        Assert.Equal(TaskScriptStatus.Reported, (await LoadItemAsync(task.TaskId, scriptId, ct)).Status);

        var reviewTaskId = await CreateAssignedReviewTaskAsync();
        var newCs = scripts[0].CsContent.Replace("nhé", "mới nhé");
        var newVi = scripts[0].ViContent.Replace("nhé", "mới nhé");
        var ketQua = await ProposalService.ResolveAsync(baoLoi.ProposalId, ReviewerUserId,
            new ResolveProposalRequest
            {
                Decision = ProposalDecision.Accepted,
                AppliedCsContent = newCs,
                AppliedViContent = newVi,
                ReviewTaskId = reviewTaskId,
                Comment = "Sửa lại cho đúng nghĩa"
            }, ct);

        Assert.Equal(ProposalStatus.Accepted, ketQua.Status);

        var luu = await Db.Scripts.AsNoTracking().SingleAsync(s => s.ScriptId == scriptId, ct);
        Assert.Contains("mới nhé", luu.CsContent, StringComparison.Ordinal);
        Assert.Contains("mới nhé", luu.ViContent, StringComparison.Ordinal);

        // Bản ghi của nội dung cũ không còn khớp transcript nên bị loại.
        Assert.All(
            await Db.Recordings.AsNoTracking().Where(r => r.ScriptId == scriptId).ToListAsync(ct),
            r => Assert.Equal(RecordingStatus.Rejected, r.Status));

        await Db.Entry(item).ReloadAsync(ct);
        Assert.Equal(TaskScriptStatus.Reported, item.Status);
        var goi = await ScriptAssignmentService.GetPackageAsync(speaker.UserId, task.TaskId, ct);
        Assert.Equal(SpeakerScriptStatus.Reported,
            Assert.Single(goi.Items, i => i.ScriptId == scriptId).Status);
    }

    [Fact]
    public async Task BaoLoi_TrenCapDaDuyet_TuChoi_GiuBanGhiVaChoCauThayThe()
    {
        var ct = TestContext.Current.CancellationToken;
        var (task, speaker, scripts) = await TaoGoiAsync(1, "report-no", ct);
        var scriptId = scripts[0].ScriptId;

        var cs = await CreateRecordingAsync(scriptId, speaker.UserId, SentenceVariant.CodeSwitching);
        cs.Status = RecordingStatus.Approved;
        var vi = await CreateRecordingAsync(scriptId, speaker.UserId, SentenceVariant.PureVietnamese);
        vi.Status = RecordingStatus.Approved;

        var item = await LoadItemAsync(task.TaskId, scriptId, ct);
        item.Status = TaskScriptStatus.Completed;
        await Db.SaveChangesAsync(ct);

        var baoLoi = await ProposalService.CreateAsync(scriptId, speaker.UserId, new CreateProposalRequest
        {
            TaskId = task.TaskId,
            Kind = ProposalKind.Report,
            ErrorReasonCode = "other"
        }, ct);

        var reviewTaskId = await CreateAssignedReviewTaskAsync();
        await ProposalService.ResolveAsync(baoLoi.ProposalId, ReviewerUserId,
            new ResolveProposalRequest
            {
                Decision = ProposalDecision.Rejected,
                Comment = "Câu đúng, giữ nguyên.",
                ReviewTaskId = reviewTaskId
            }, ct);

        await Db.Entry(item).ReloadAsync(ct);
        Assert.Equal(TaskScriptStatus.Reported, item.Status);
        Assert.All(
            await Db.Recordings.AsNoTracking().Where(r => r.ScriptId == scriptId).ToListAsync(ct),
            r => Assert.Equal(RecordingStatus.Approved, r.Status));
    }

    [Fact]
    public async Task NopBanGhi_KhongMoLaiCauSkippedCuaTaskKhac()
    {
        var ct = TestContext.Current.CancellationToken;
        var (taskA, speaker, scripts) = await TaoGoiAsync(1, "cross-a", ct);
        var scriptId = scripts[0].ScriptId;

        var taskB = await CreateTaskAsync(
            taskA.WaveId!.Value, TaskType.Recording, 1, ManagerUserId,
            DateTimeOffset.UtcNow.AddDays(10));
        Db.TaskAssignments.Add(new TaskAssignment
        {
            TaskId = taskB.TaskId,
            UserId = speaker.UserId,
            AssignmentStatus = AssignmentStatus.Active,
            AssignedAt = DateTimeOffset.UtcNow,
            TargetQty = 1
        });
        Db.TaskScripts.Add(new TaskScript
        {
            TaskId = taskB.TaskId,
            ScriptId = scriptId,
            AssigneeUserId = speaker.UserId,
            Status = TaskScriptStatus.Skipped,
            IncludedAt = DateTimeOffset.UtcNow
        });
        await Db.SaveChangesAsync(ct);

        await NopAsync(speaker, scriptId, taskA.TaskId, ct);

        var itemB = await Db.TaskScripts.AsNoTracking()
            .SingleAsync(ts => ts.TaskId == taskB.TaskId && ts.ScriptId == scriptId, ct);
        Assert.Equal(TaskScriptStatus.Skipped, itemB.Status);
    }
}
