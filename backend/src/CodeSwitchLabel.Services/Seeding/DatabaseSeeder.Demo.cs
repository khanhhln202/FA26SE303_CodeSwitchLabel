using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Repositories.Entities;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CodeSwitchLabel.Services.Seeding;

/// <summary>
/// Dữ liệu để thao tác thử: câu do người đọc tự nộp, và hai task mẫu đã có người nhận và mục.
///
/// Mọi hàng đều đi qua ĐÚNG đường đi thật của ứng dụng — sinh mã bằng hàm của database, chốt
/// trạng thái bằng trigger chứ không ghi thẳng — nên dữ liệu mẫu không tạo ra một thứ mà
/// sản phẩm thật không tạo ra được.
///
/// Phần này CHỈ chạy ở môi trường phát triển: nó bật khi có khoá Seed:DefaultPassword,
/// và bản chạy thật bỏ trống khoá đó nên không seed gì cả.
/// </summary>
public static partial class DatabaseSeeder
{
    /// <summary>
    /// Câu do chính người đọc nộp, chia đều bốn trạng thái để nhánh đóng góp trong
    /// GET /api/speaker/stats có đủ số để đọc.
    /// </summary>
    private static async Task SeedSpeakerScriptsAsync(
        CodeSwitchLabelDbContext db, DemoUserIds ids, CancellationToken ct)
    {
        if (await db.Scripts.AnyAsync(s => s.CreatedBy == ids.Speaker, ct)) return;

        // Bốn câu Validated phía cuối không chỉ để đẹp số liệu: chúng làm nhiên liệu cho
        // task thu âm mẫn.
        (string Cs, string Vi, string Domain, (string En, string Vi)[] Pairs)[] seeds =
        [
            ("[vi]Sáng mai [en]laptop [vi]của mình [en]không [vi]lên nguồn nữa",
             "[vi]Sáng mai máy tính của mình không khởi động lên nữa",
             "ItTechnology", [("laptop", "máy tính"), ("không", "không")]),

            ("[vi]Bọn mình [en]deploy [vi]bản [en]release [vi]thứ hai rồi đấy",
             "[vi]Nhóm mình đã triển khai bản phát hành thứ hai rồi đấy",
             "ItTechnology", [("deploy", "triển khai"), ("release", "phát hành")]),

            ("[vi]Cô ấy [en]interview [vi]được [en]offer [vi]rồi anh ơi",
             "[vi]Cô ấy đã phỏng vấn và nhận được lời mời rồi anh ơi",
             "DailyLife", [("interview", "phỏng vấn"), ("offer", "lời mời")]),

            ("[vi]Hôm nay [en]traffic [vi]ở cầu Sài Gòn [en]kẹt [vi]lắm",
             "[vi]Hôm nay giao thông ở cầu Sài Gòn ùn tắc lắm",
             "DailyLife", [("traffic", "giao thông"), ("kẹt", "ùn tắc")]),

            ("[vi]Cả nhóm [en]agree [vi]dời [en]deadline [vi]thêm một tuần",
             "[vi]Cả nhóm đồng ý dời hạn chót thêm một tuần",
             "Education", [("agree", "đồng ý"), ("deadline", "hạn chót")]),

            ("[vi]Bác sĩ bảo anh [en]rest [vi]thêm [en]recovery [vi]một ngày",
             "[vi]Bác sĩ bảo anh nghỉ ngơi thêm một ngày nữa",
             "DailyLife", [("rest", "nghỉ ngơi"), ("recovery", "hồi phục")]),

            ("[vi]Em [en]pull [vi]nhầm [en]branch [vi]nên mất [en]code [vi]rồi",
             "[vi]Em kéo nhầm nhánh nên mất mã nguồn rồi",
             "ItTechnology", [("pull", "kéo"), ("branch", "nhánh"), ("code", "mã")]),

            ("[vi]Bài [en]thesis [vi]của em hạ nộp [en]deadline [vi]tháng sau",
             "[vi]Luận văn của em hạ nộp tháng sau",
             "Education", [("thesis", "luận văn"), ("deadline", "hạn chót")]),

            ("[vi]Cà phê [en]free [vi]ở [en]quầy [vi]đối diện nhà ga",
             "[vi]Quán cà phê miễn phí ở đối diện nhà ga",
             "DailyLife", [("free", "miễn phí"), ("quầy", "quần")])
        ];

        // Năm câu đầu đi qua bước duyệt nội dung như thật; bốn câu sau giữ nguyên trạng thái
        // tương ứng với từng kịch bản mà UI cần thấy.
        (int SeedIndex, ScriptStatus Status)[] plan =
        [
            (0, ScriptStatus.Validated),
            (1, ScriptStatus.Validated),
            (2, ScriptStatus.Validated),
            (3, ScriptStatus.Validated),
            (4, ScriptStatus.Validated),
            (5, ScriptStatus.PendingValidation),
            (6, ScriptStatus.PendingValidation),
            (7, ScriptStatus.Rejected),
            (8, ScriptStatus.Deactivated)
        ];

        foreach (var (index, status) in plan)
        {
            var seed = seeds[index];
            await CreateScriptAsync(db, seed.Cs, seed.Vi, seed.Domain, seed.Pairs, ids.Speaker, ct, status);
        }
    }

    /// <summary>
    /// Một task thu âm và một task duyệt, đã giao cho người nhận và đã có mục.
    /// </summary>
    private static async Task SeedTasksAsync(
        CodeSwitchLabelDbContext db,
        DemoUserIds ids,
        ILogger? logger,
        CancellationToken ct)
    {
        // Chặn theo tên task mẫu chứ không phải "đã có task nào chưa": máy đang dùng có sẵn
        // task do người thao tác tạo, và dữ liệu mẫu vẫn phải thêm vào được bên cạnh chúng.
        var existing = await db.WorkTasks.FirstOrDefaultAsync(t => t.Description == RecordingTaskName, ct);
        if (existing is not null)
        {
            if (existing.CreatedBy == ids.Manager && existing.TaskType == TaskType.Recording &&
                existing.Status == WorkTaskStatus.InProgress && existing.TargetQty == 8)
                await RepairDemoQuotaAsync(db, existing, ids.Speaker, ct);
            return;
        }

        // Chỉ dùng chiến dịch mà CHÍNH manager demo được giao. Trigger
        // trg_task_creator_assigned đòi created_by = wave.assigned_to, nên lấy "chiến
        // dịch nhỏ wave_id nhất" là lấy nhầm khi máy đã có chiến dịch của người khác:
        // database của test đúng là tình huống đó (Test Wave giao cho
        // manager@test.local, còn task thì do manager@codeswitchlabel.local tạo).
        var wave = await db.Waves.AsNoTracking()
            .Where(c => c.AssignedTo == ids.Manager)
            .OrderBy(c => c.WaveId)
            .FirstOrDefaultAsync(ct);

        if (wave is null)
        {
            logger?.LogWarning(
                "Bỏ qua task mẫu: chưa có chiến dịch nào được giao cho manager demo (user {ManagerId}). " +
                "Tạo một chiến dịch rồi giao cho manager demo, khởi động lại API là có task mẫu.",
                ids.Manager);
            return;
        }

        var now = DateTimeOffset.UtcNow;

        var startDate = DateOnly.FromDateTime(now.Date);
        var deadline = EndOfWaveDay(startDate.AddDays(30));

        var scriptIds = await SelectDemoScriptsAsync(db, wave.Domain, 8, ct);
        var available = scriptIds.Count;
        if (available == 0) return;

        var recordingTask = new WorkTask
        {
            WaveId = wave.WaveId,
            CreatedBy = ids.Manager,
            TaskType = TaskType.Recording,
            Domain = wave.Domain, // TEAM_003
            Description = RecordingTaskName,
            TargetQty = available,
            StartDate = startDate,
            Deadline = deadline,
            Status = WorkTaskStatus.InProgress,
            CreatedAt = now
        };

        var reviewTask = new WorkTask
        {
            WaveId = wave.WaveId,
            CreatedBy = ids.Manager,
            TaskType = TaskType.Review,
            Domain = wave.Domain, // TEAM_003
            Description = ReviewTaskName,
            TargetQty = Math.Min(4, available),
            StartDate = startDate,
            Deadline = deadline,
            Status = WorkTaskStatus.InProgress,
            CreatedAt = now
        };

        db.WorkTasks.AddRange(recordingTask, reviewTask);
        await db.SaveChangesAsync(ct);

        // Trạng thái đang chạy thì phải có người nhận — không có thì không ai làm được
        // và demo sẽ hiện nhiệm vụ không có người nhận trên màn hình Task Manager.
        db.TaskAssignments.AddRange(
            new TaskAssignment
            {
                TaskId = recordingTask.TaskId,
                UserId = ids.Speaker,
                AssignedAt = now,
                AssignmentStatus = AssignmentStatus.Active,
                TargetQty = recordingTask.TargetQty
            },
            new TaskAssignment
            {
                TaskId = reviewTask.TaskId,
                UserId = ids.Reviewer,
                AssignedAt = now,
                AssignmentStatus = AssignmentStatus.Active,
                TargetQty = reviewTask.TargetQty
            });

        await db.SaveChangesAsync(ct);

        await SeedDemoRecordingTaskItemsAsync(db, recordingTask, logger, ct, scriptIds);
    }

    // Chỉ sửa gói mẫu ban đầu, không ghi đè quota đã được phân công lại.
    internal static async Task RepairDemoQuotaAsync(
        CodeSwitchLabelDbContext db, WorkTask task, long speakerId, CancellationToken ct)
    {
        var assignments = await db.TaskAssignments.Where(a => a.TaskId == task.TaskId).ToListAsync(ct);
        if (assignments is not [{ AssignmentStatus: AssignmentStatus.Active } speaker] ||
            speaker.UserId != speakerId || speaker.TargetQty != task.TargetQty) return;

        var items = await db.TaskScripts.Where(ts => ts.TaskId == task.TaskId)
            .Select(ts => new { ts.Status, ts.AssigneeUserId }).Take(task.TargetQty).ToListAsync(ct);
        var count = items.Count;
        if (count == 0 || count >= task.TargetQty ||
            items.Any(item => item.Status != TaskScriptStatus.Pending || item.AssigneeUserId != speakerId)) return;

        task.TargetQty = count;
        speaker.TargetQty = count;
        await db.SaveChangesAsync(ct);
    }

    private static Task<List<string>> SelectDemoScriptsAsync(
        CodeSwitchLabelDbContext db, string domain, int limit, CancellationToken ct) =>
        db.Scripts.Where(s => s.Status == ScriptStatus.Validated && s.Domain == domain)
            .OrderBy(s => s.CreatedAt).ThenBy(s => s.ScriptId)
            .Select(s => s.ScriptId).Take(limit).ToListAsync(ct);

    /// <summary>
    /// Mục cho task thu âm: các cặp câu đã qua duyệt nội dung và CÙNG chủ đề với task.
    ///
    /// Lọc theo chủ đề là điều kiện bắt buộc, không phải cho gọn: trigger
    /// trg_task_script_validation chặn mọi dòng task_script có script.domain khác
    /// task.domain. Cả mẻ đi trong một SaveChanges nên chỉ một câu lệch chủ đề là đổ
    /// toàn bộ, và task mẫu ra KHÔNG mục nào. Program.cs bắt ngoại lệ đó rồi chỉ ghi một
    /// dòng cảnh báo lúc khởi động, nên hỏng kiểu này lọt rất êm: API vẫn lên, demo vẫn
    /// vào được, chỉ Speaker là không có câu nào để thu.
    /// </summary>
    /// <remarks>
    /// internal chứ không private để DemoSeedTaskItemsTests gọi được CHÍNH hàm này thay vì
    /// chép lại câu truy vấn — bản chép lại thì sửa một bên vẫn xanh.
    /// </remarks>
    internal static async Task SeedDemoRecordingTaskItemsAsync(
        CodeSwitchLabelDbContext db, WorkTask task, ILogger? logger, CancellationToken ct,
        List<string>? scriptIds = null)
    {
        var now = DateTimeOffset.UtcNow;
        scriptIds ??= await SelectDemoScriptsAsync(db, task.Domain, task.TargetQty, ct);

        // Thiếu câu thì vẫn giao task với số mục có được: task mẫu ít mục vẫn demo được,
        // còn im lặng thì người dựng máy không biết vì sao tiến độ không bao giờ đủ.
        if (scriptIds.Count < task.TargetQty)
        {
            logger?.LogWarning(
                "Task thu âm mẫu {TaskId} chỉ nhận {Found}/{Target} mục: chủ đề {Domain} chưa có " +
                "đủ cặp câu đã duyệt nội dung. Nhập thêm câu cùng chủ đề rồi bổ sung mục trên " +
                "màn hình Task Manager là đủ chỉ tiêu.",
                task.TaskId, scriptIds.Count, task.TargetQty, task.Domain);
        }

        // Gói câu cố định: mục mẫu phải ghim vào Speaker nhận task, nếu không màn hình
        // gói câu của Speaker demo sẽ rỗng.
        var speakerId = await db.TaskAssignments
            .Where(a => a.TaskId == task.TaskId && a.AssignmentStatus == AssignmentStatus.Active)
            .Select(a => (long?)a.UserId)
            .FirstOrDefaultAsync(ct);

        db.TaskScripts.AddRange(scriptIds.Select(scriptId => new TaskScript
        {
            TaskId = task.TaskId,
            ScriptId = scriptId,
            AssigneeUserId = speakerId,
            Status = TaskScriptStatus.Pending,
            IncludedAt = now
        }));

        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Tên hai task mẫu. Dùng chung làm khoá chống chạy trùng: đổi tên thì seeder tạo lại,
    /// nên đừng sửa vì thích — nó cũng là thứ hiện trên giao diện cho dễ nhận ra.
    /// </summary>
    private const string RecordingTaskName = "Ghi âm đợt mẫu";
    private const string ReviewTaskName = "Duyệt bản ghi đợt mẫu";

    /// <summary>Múi giờ dùng để lưu deadline ở cuối ngày Việt Nam.</summary>
    internal static readonly TimeSpan WaveTimeZone = VietnamTime.Offset;

    /// <summary>
    /// 23:59:59 giờ Việt Nam của ngày kết thúc task, đổi sang UTC.
    ///
    /// Ngày lịch được hiểu theo múi giờ Việt Nam, nên chuyển ngày kết thúc task sang UTC
    /// sau khi đặt giờ 23:59:59 tại múi giờ +07:00.
    ///
    /// Phải trả về DateTimeOffset có offset 0: Npgsql từ chối ghi DateTimeOffset lệch UTC
    /// vào cột timestamptz.
    /// </summary>
    internal static DateTimeOffset EndOfWaveDay(DateOnly day) =>
        new DateTimeOffset(day.ToDateTime(new TimeOnly(23, 59, 59)), WaveTimeZone).ToUniversalTime();
}
