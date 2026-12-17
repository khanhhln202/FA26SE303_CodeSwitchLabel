using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Services.Seeding;
using CodeSwitchLabel.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeSwitchLabel.Tests.Integration;

/// <summary>
/// Task thu âm mẫu chỉ được nhận cặp câu CÙNG chủ đề với task.
///
/// Ngày 09/12/2026, mọi lần dựng mới đều ra task mẫu KHÔNG mục nào.
/// SeedDemoRecordingTaskItemsAsync lấy 8 câu Validated đầu theo ngày tạo mà không lọc chủ đề,
/// trong khi câu mẫu rải ba chủ đề (ItTechnology, DailyLife, Education) còn task mẫu lấy chủ đề
/// của đợt — ItTechnology. Trigger trg_task_script_validation chặn câu lệch chủ đề:
///
///   task 1 domain (ItTechnology) does not match script s_121000000001 domain (Education)
///   PL/pgSQL function fn_validate_task_script() line 24 at RAISE
///
/// Cả mẻ đi trong một SaveChanges nên một câu lệch làm đổ toàn bộ. Program.cs bắt ngoại lệ đó
/// rồi chỉ ghi "Demo seed thất bại, API vẫn chạy", nên API vẫn lên và lỗi lọt rất êm — Speaker
/// mở task mẫu ra thì không có câu nào để thu.
///
/// Giàn thử của CI không bắt được: nó tạo "Test Wave" trước khi API khởi động nên SeedWaveAsync
/// bỏ qua, và đợt duy nhất ấy giao cho manager@test.local chứ không phải manager demo, nên
/// SeedTasksAsync dừng ở nhánh "Bỏ qua task mẫu" và hàm này không hề chạy. Test này gọi thẳng
/// vào hàm để bịt đúng chỗ đó.
/// </summary>
[Trait("Category", "Integration")]
[Collection("Database")]
public sealed class DemoSeedTaskItemsTests(DatabaseFixture fixture)
    : IntegrationTestBase(fixture)
{
    /// <summary>Chủ đề mà CreateWaveAsync và CreateTaskAsync của giàn thử dùng.</summary>
    private const string ChuDeTask = "ItTechnology";

    [Fact]
    public async Task LapMucTaskMau_ChiLayCauCungChuDeVoiTask()
    {
        var ct = TestContext.Current.CancellationToken;

        // Câu đã duyệt nội dung ở chủ đề KHÁC: đúng thứ làm đổ cả mẻ trước bản sửa.
        await TaoCauDaDuyetAsync("Education");
        await TaoCauDaDuyetAsync("DailyLife");

        // Và một câu cùng chủ đề, để task mẫu chắc chắn có thứ để nhận.
        await TaoCauDaDuyetAsync(ChuDeTask);

        // Chỉ tiêu bằng tổng số câu đã duyệt: câu truy vấn không lọc chủ đề sẽ quét hết
        // và chắc chắn gặp câu lệch, bất kể database dùng chung còn những gì của test khác.
        var soCauDaDuyet = await Db.Scripts
            .CountAsync(s => s.Status == ScriptStatus.Validated, ct);

        var soCauCungChuDe = await Db.Scripts
            .CountAsync(s => s.Status == ScriptStatus.Validated && s.Domain == ChuDeTask, ct);

        var task = await TaoTaskThuAmAsync(soCauDaDuyet);

        // Act — đúng hàm API gọi lúc khởi động. Trước bản sửa, dòng này ném DbUpdateException
        // vì trigger trg_task_script_validation từ chối câu Education.
        await DatabaseSeeder.SeedDemoRecordingTaskItemsAsync(Db, task, logger: null, ct);

        var mucDaGan = await Db.TaskScripts.AsNoTracking()
            .Where(ts => ts.TaskId == task.TaskId)
            .Select(ts => new { ts.ScriptId, ts.Script.Domain })
            .ToListAsync(ct);

        Assert.Equal(ChuDeTask, task.Domain);
        Assert.True(soCauDaDuyet > soCauCungChuDe, "phải còn câu đã duyệt ở chủ đề khác");
        Assert.Equal(soCauCungChuDe, mucDaGan.Count);
        Assert.All(mucDaGan, x => Assert.Equal(ChuDeTask, x.Domain));
    }

    /// <summary>
    /// Chỉ tiêu lớn hơn số câu dùng được thì vẫn giao task với số mục có được —
    /// không ném, không để lại task rỗng.
    /// </summary>
    [Fact]
    public async Task LapMucTaskMau_ThieuCauThiLayHetSoCoDuoc()
    {
        var ct = TestContext.Current.CancellationToken;

        var soCauCungChuDe = await Db.Scripts
            .CountAsync(s => s.Status == ScriptStatus.Validated && s.Domain == ChuDeTask, ct);

        var task = await TaoTaskThuAmAsync(soCauCungChuDe + 5);

        await DatabaseSeeder.SeedDemoRecordingTaskItemsAsync(Db, task, logger: null, ct);

        var soMuc = await Db.TaskScripts.CountAsync(ts => ts.TaskId == task.TaskId, ct);

        Assert.Equal(soCauCungChuDe, soMuc);
    }

    [Theory]
    [InlineData(TaskScriptStatus.Pending, 4)]
    [InlineData(TaskScriptStatus.Rejected, 8)]
    [InlineData(TaskScriptStatus.Buffer, 8)]
    public async Task RepairDemoQuota_OnlyChangesOriginalPackage(TaskScriptStatus status, int expected)
    {
        var ct = TestContext.Current.CancellationToken;
        for (var index = 0; index < 4; index++) await TaoCauDaDuyetAsync(ChuDeTask);
        var task = await TaoTaskThuAmAsync(4);
        var speaker = new TaskAssignment
        {
            TaskId = task.TaskId, UserId = SpeakerUserId, AssignedAt = DateTimeOffset.UtcNow,
            AssignmentStatus = AssignmentStatus.Active, TargetQty = 8
        };
        Db.TaskAssignments.Add(speaker);
        await Db.SaveChangesAsync(ct);
        await DatabaseSeeder.SeedDemoRecordingTaskItemsAsync(Db, task, null, ct);
        var item = await Db.TaskScripts.FirstAsync(ts => ts.TaskId == task.TaskId, ct);
        item.Status = status;
        task.TargetQty = 8;
        await Db.SaveChangesAsync(ct);

        await DatabaseSeeder.RepairDemoQuotaAsync(Db, task, SpeakerUserId, ct);
        await DatabaseSeeder.RepairDemoQuotaAsync(Db, task, SpeakerUserId, ct);
        Assert.Equal(expected, task.TargetQty);
        Assert.Equal(expected, speaker.TargetQty);
        Assert.Equal(4, await Db.TaskScripts.CountAsync(ts => ts.TaskId == task.TaskId, ct));
    }

    // ---------------------------------------------------------------- giàn thử

    /// <summary>
    /// Câu đã duyệt nội dung với nội dung duy nhất: uq_script_cs_content_md5 và
    /// uq_script_vi_content_md5 chặn trùng, mà database dùng chung đã có sẵn câu mẫu của seeder.
    /// </summary>
    private async Task TaoCauDaDuyetAsync(string chuDe)
    {
        var nhan = $"{Guid.NewGuid():N}"[..8];

        await CreateValidatedScriptAsync(
            $"[vi]Câu mẫu [en]{nhan} [vi]cho task thu âm",
            $"[vi]Câu mẫu {nhan} cho task thu âm",
            chuDe, ManagerUserId);
    }

    /// <summary>
    /// Đợt và task thu âm cùng chủ đề ItTechnology: trg_task_wave_domain đòi task.domain
    /// trùng wave.domain, còn trg_task_creator_assigned đòi task.created_by = wave.assigned_to.
    /// </summary>
    private async Task<WorkTask> TaoTaskThuAmAsync(int chiTieu)
    {
        var ct = TestContext.Current.CancellationToken;

        // ck_wave_target_qty buộc chỉ tiêu đợt nằm trong 2000..5000.
        var wave = await CreateWaveAsync($"Đợt task mẫu {Guid.NewGuid():N}", 2000,
            DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)),
            DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30)), ManagerUserId, WaveStatus.Open);

        wave.AssignedTo = ManagerUserId;
        await Db.SaveChangesAsync(ct);

        return await CreateTaskAsync(wave.WaveId, TaskType.Recording, chiTieu, ManagerUserId,
            DateTimeOffset.UtcNow.AddDays(10));
    }
}
