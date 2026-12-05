using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CodeSwitchLabel.Tests.Integration;

/// <summary>
/// Task thu âm thuộc một đợt phải lấp được mục từ KHO CHUNG (script.wave_id NULL).
///
/// Ngày 05/12/2026 trên máy chủ: 15.015 câu, TẤT CẢ đều wave_id NULL, 15 đợt không đợt nào
/// có câu riêng. FindScriptCandidatesAsync lúc đó chỉ nhận `s.WaveId == waveId`, nên mọi
/// task thu âm thuộc đợt đều lấp được 0 mục, rồi bước giao người chết với 422
/// target_exceeds_items ("Chỉ tiêu 1800 vượt quá 0 mục người nhận làm được").
///
/// Vế đó còn đánh nhau với CountAvailableScriptsAsync — hàm đứng sau
/// GET /api/waves/available-scripts mà màn hình tạo task đang gọi — vì hàm ấy đếm đúng câu
/// `WaveId == null` là "câu dùng được cho đợt". Màn hình báo còn 5005 câu rồi task ra 0 mục.
/// </summary>
[Trait("Category", "Integration")]
[Collection("Database")]
public sealed class WaveTaskAutoFillPoolTests(DatabaseFixture fixture)
    : IntegrationTestBase(fixture)
{
    [Fact]
    public async Task LapMucChoTaskTrongDot_LayDuocCauTuKhoChung()
    {
        var ct = TestContext.Current.CancellationToken;
        var wave = await TaoDotAsync();

        // Câu thuộc KHO CHUNG: wave_id NULL, đúng như toàn bộ 15.015 câu trên máy chủ.
        var cauKhoChung = await TaoCauKhoChungAsync(3);
        var task = await CreateTaskAsync(wave.WaveId, TaskType.Recording, 3, ManagerUserId,
            DateTimeOffset.UtcNow.AddDays(10));

        // Act — đúng đường mà POST /api/tasks/{id}/items và endpoint wave autoFill=true dùng.
        var result = await TaskService.AddItemsAsync(
            task.TaskId,
            new AddTaskItemsRequest
            {
                AutoFill = new AutoFillCriteria { Count = 3, Domain = "ItTechnology" }
            },
            ct, ManagerUserId);

        // Assert — lấp đủ 3 mục. Trước bản sửa, con số này là 0.
        Assert.Equal(3, result.Added);

        // Giàn thử dùng chung một database nên không chốt được ĐÚNG ba câu vừa tạo: thứ tự
        // là FIFO theo hàng đợi chung nên câu cũ hơn của test khác được lấy trước. Thứ cần
        // ghim là bất biến của bản sửa — mọi câu lấy được đều thuộc kho chung hoặc thuộc
        // chính đợt này, không bao giờ là câu của đợt khác.
        var daLay = await Db.TaskScripts.AsNoTracking()
            .Where(ts => ts.TaskId == task.TaskId)
            .Select(ts => new { ts.ScriptId, ts.Script.WaveId })
            .ToListAsync(ct);

        Assert.Equal(3, daLay.Count);
        Assert.All(daLay, x =>
            Assert.True(x.WaveId is null || x.WaveId == wave.WaveId,
                $"Câu {x.ScriptId} thuộc đợt {x.WaveId}, không phải kho chung hay đợt {wave.WaveId}"));
        Assert.NotEmpty(cauKhoChung);
    }

    /// <summary>
    /// Câu RIÊNG của đợt vẫn phải lấy được — bản sửa mở rộng kho ứng viên, không đổi chỗ nào khác.
    /// </summary>
    [Fact]
    public async Task LapMucChoTaskTrongDot_VanLayDuocCauRiengCuaDot()
    {
        var ct = TestContext.Current.CancellationToken;
        var wave = await TaoDotAsync();

        var cauCuaDot = await TaoCauKhoChungAsync(2);
        await Db.Scripts.Where(s => cauCuaDot.Contains(s.ScriptId))
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.WaveId, wave.WaveId), ct);
        Db.ChangeTracker.Clear();

        var task = await CreateTaskAsync(wave.WaveId, TaskType.Recording, 2, ManagerUserId,
            DateTimeOffset.UtcNow.AddDays(10));

        var result = await TaskService.AddItemsAsync(
            task.TaskId,
            new AddTaskItemsRequest
            {
                AutoFill = new AutoFillCriteria { Count = 2, Domain = "ItTechnology" }
            },
            ct, ManagerUserId);

        Assert.Equal(2, result.Added);
    }

    // ---------------------------------------------------------------- giàn thử

    private async Task<Wave> TaoDotAsync()
    {
        // ck_wave_target_qty buộc chỉ tiêu đợt nằm trong 2000..5000.
        var wave = await CreateWaveAsync($"Đợt kho chung {Guid.NewGuid():N}", 2000,
            DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)),
            DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30)), ManagerUserId, WaveStatus.Open);

        wave.AssignedTo = ManagerUserId;
        await Db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return wave;
    }

    private async Task<List<string>> TaoCauKhoChungAsync(int soCau)
    {
        var ids = new List<string>(soCau);
        for (var i = 0; i < soCau; i++)
        {
            var nhan = $"{Guid.NewGuid():N}"[..8];
            var script = await CreateValidatedScriptAsync(
                $"[vi]Cau [en]{nhan} [vi]nay", $"[vi]Cau {nhan} nay",
                "ItTechnology", ManagerUserId);
            ids.Add(script.ScriptId);
        }
        return ids;
    }
}
