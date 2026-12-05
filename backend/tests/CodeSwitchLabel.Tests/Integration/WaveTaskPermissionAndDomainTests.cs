using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Tests.Infrastructure;
using Xunit;

namespace CodeSwitchLabel.Tests.Integration;

/// <summary>
/// Kiểm thử toàn diện quyền Task Manager, xoá đợt, xoá nhiệm vụ và ràng buộc chủ đề (domain).
/// </summary>
[Collection("Database")]
[Trait("Category", "Integration")]
public sealed class WaveTaskPermissionAndDomainTests(DatabaseFixture fixture) : ApiTestBase(fixture)
{
    /// <summary>
    /// Task Manager KHÔNG còn mở được đợt.
    ///
    /// <para>
    /// Trước đây test này khoá hành vi ngược lại: manager tạo đợt thì service tự gán đợt cho
    /// chính họ. Điều đó đi vòng qua Admin, trong khi đợt là tầng Admin giao việc xuống —
    /// manager tự cấp việc cho mình thì chuỗi uỷ quyền chỉ còn trên giấy.
    /// </para>
    /// </summary>
    [Fact]
    public async Task TaskManager_KhongConMoDuocChienDich_Tra403()
    {
        var managerToken = await GetManagerTokenAsync();

        var response = await PostAsync("/api/waves", new
        {
            waveName = $"Đợt của TaskManager {Guid.NewGuid():N}",
            domain = "ItTechnology",
            targetQty = 2000,
            startDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)),
            endDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30))
        }, managerToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>
    /// Admin mở đợt và giao luôn cho Task Manager trong CÙNG một lần gọi.
    ///
    /// <para>
    /// Đây là đường thay thế cho hành vi tự gán đã bỏ. Tách làm hai lần gọi thì giữa chúng
    /// đợt không thuộc về ai và không manager nào nhìn thấy.
    /// </para>
    /// </summary>
    [Fact]
    public async Task Admin_TaoChienDich_VaGiaoLuonChoManager()
    {
        var adminToken = await GetAdminTokenAsync();
        var managerToken = await GetManagerTokenAsync();
        var managerId = await LayUserIdAsync(managerToken);

        var response = await PostAsync("/api/waves", new
        {
            waveName = $"Đợt Admin giao {Guid.NewGuid():N}",
            domain = "ItTechnology",
            targetQty = 2000,
            startDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)),
            endDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30)),
            assignedToUserId = managerId
        }, adminToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var created = doc.RootElement;
        Assert.Equal(managerId, created.GetProperty("assignedTo").GetInt64());
        Assert.Equal("ItTechnology", created.GetProperty("domain").GetString());

        // Người tạo vẫn là Admin — giao việc không phải là chuyển quyền sở hữu bản ghi.
        Assert.NotEqual(managerId, created.GetProperty("createdBy").GetInt64());
    }

    [Fact]
    public async Task Admin_TaoTaskTrongDot_DuocGiaoChoTaskManager()
    {
        var adminToken = await GetAdminTokenAsync();
        var managerToken = await GetManagerTokenAsync();
        var managerId = await LayUserIdAsync(managerToken);
        var waveId = await TaoDotChoManagerAsync(managerToken);

        var response = await PostAsync("/api/tasks", new
        {
            waveId,
            taskType = "Recording",
            domain = "ItTechnology",
            description = "Task do Admin giao cho Task Manager",
            targetQty = 1,
            startDate = DateOnly.FromDateTime(DateTime.UtcNow),
            deadline = DateTimeOffset.UtcNow.AddDays(7),
            managerId
        }, adminToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var taskId = doc.RootElement.GetProperty("summary").GetProperty("taskId").GetInt64();
        Assert.Equal(managerId, doc.RootElement.GetProperty("summary").GetProperty("managerId").GetInt64());

        var managerView = await GetAsync($"/api/tasks/{taskId}", managerToken);
        Assert.Equal(HttpStatusCode.OK, managerView.StatusCode);
    }

    [Fact]
    public async Task TaskManager_TaoTaskTrongChienDichChinhMinh_ThanhCong()
    {
        var managerToken = await GetManagerTokenAsync();
        var waveId = await TaoChienDichChoManagerAsync(managerToken, "ItTechnology");

        var response = await PostAsync("/api/tasks", new
        {
            waveId,
            taskType = "Recording",
            domain = "ItTechnology",
            description = "Task trong đợt do chính manager tạo",
            targetQty = 10,
            startDate = DateOnly.FromDateTime(DateTime.UtcNow),
            deadline = DateTimeOffset.UtcNow.AddDays(7)
        }, managerToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task TaskManager_SuaVaXoaChienDichCuaChinhMinh_ThanhCong()
    {
        var managerToken = await GetManagerTokenAsync();
        var waveId = await TaoChienDichChoManagerAsync(managerToken, "ItTechnology");

        // 1. Sửa
        var patchRes = await PatchAsync($"/api/waves/{waveId}", new
        {
            waveName = "Tên đợt đã đổi"
        }, managerToken);
        Assert.Equal(HttpStatusCode.OK, patchRes.StatusCode);

        // 2. Xoá
        var deleteRes = await DeleteAsync($"/api/waves/{waveId}", managerToken);
        Assert.Equal(HttpStatusCode.NoContent, deleteRes.StatusCode);

        // 3. Không còn tìm thấy
        var getRes = await GetAsync($"/api/waves/{waveId}", managerToken);
        Assert.Equal(HttpStatusCode.NotFound, getRes.StatusCode);
    }

    [Fact]
    public async Task Admin_TaoChienDich_ChuaGanChoAi()
    {
        var adminToken = await GetAdminTokenAsync();

        var response = await PostAsync("/api/waves", new
        {
            waveName = $"Đợt do Admin tạo {Guid.NewGuid():N}",
            domain = "Education",
            targetQty = 2000,
            startDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)),
            endDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30))
        }, adminToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.True(doc.RootElement.GetProperty("assignedTo").ValueKind == JsonValueKind.Null);
    }

    [Fact]
    public async Task TaskManager_KhongTheSuaHoacXoaChienDichCuaNguoiKhac()
    {
        var adminToken = await GetAdminTokenAsync();
        var managerToken = await GetManagerTokenAsync();

        // Admin tạo chiến dịch và chưa giao cho manager này
        var response = await PostAsync("/api/waves", new
        {
            waveName = $"Đợt của Admin {Guid.NewGuid():N}",
            domain = "ItTechnology",
            targetQty = 2000,
            startDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)),
            endDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30))
        }, adminToken);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var waveId = doc.RootElement.GetProperty("waveId").GetInt64();

        // Manager cố sửa -> 403
        var patchRes = await PatchAsync($"/api/waves/{waveId}", new
        {
            waveName = "Manager cố sửa đợt của Admin"
        }, managerToken);
        Assert.Equal(HttpStatusCode.Forbidden, patchRes.StatusCode);

        // Manager cố xoá -> 403
        var deleteRes = await DeleteAsync($"/api/waves/{waveId}", managerToken);
        Assert.Equal(HttpStatusCode.Forbidden, deleteRes.StatusCode);
    }

    [Fact]
    public async Task XoaChienDich_TaskConTuDongThanhDocLap()
    {
        var managerToken = await GetManagerTokenAsync();
        var waveId = await TaoChienDichChoManagerAsync(managerToken, "ItTechnology");

        // Tạo task trong đợt
        var taskRes = await PostAsync("/api/tasks", new
        {
            waveId,
            taskType = "Recording",
            domain = "ItTechnology",
            description = "Task sẽ thành độc lập sau khi đợt bị xoá",
            targetQty = 10,
            startDate = DateOnly.FromDateTime(DateTime.UtcNow),
            deadline = DateTimeOffset.UtcNow.AddDays(7)
        }, managerToken);
        Assert.Equal(HttpStatusCode.Created, taskRes.StatusCode);

        using var taskDoc = JsonDocument.Parse(await taskRes.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var taskId = taskDoc.RootElement.GetProperty("summary").GetProperty("taskId").GetInt64();

        // Xoá đợt
        var delCampRes = await DeleteAsync($"/api/waves/{waveId}", managerToken);
        Assert.Equal(HttpStatusCode.NoContent, delCampRes.StatusCode);

        // Kiểm tra task con: vẫn còn và waveId == null!
        var getTaskRes = await GetAsync($"/api/tasks/{taskId}", managerToken);
        Assert.Equal(HttpStatusCode.OK, getTaskRes.StatusCode);

        using var getTaskDoc = JsonDocument.Parse(await getTaskRes.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var summary = getTaskDoc.RootElement.GetProperty("summary");
        Assert.True(summary.GetProperty("waveId").ValueKind == JsonValueKind.Null);
    }

    [Fact]
    public async Task GanTaskLechChuDeVaoChienDich_BaoLoi422()
    {
        var managerToken = await GetManagerTokenAsync();
        var eduWaveId = await TaoChienDichChoManagerAsync(managerToken, "Education");

        // 1. Tạo trực tiếp task lệch chủ đề vào đợt -> 422
        var createMismatchedRes = await PostAsync("/api/tasks", new
        {
            waveId = eduWaveId,
            taskType = "Recording",
            domain = "ItTechnology", // Lệch với Education!
            description = "Task IT trong đợt Giáo dục",
            targetQty = 10,
            startDate = DateOnly.FromDateTime(DateTime.UtcNow),
            deadline = DateTimeOffset.UtcNow.AddDays(7)
        }, managerToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, createMismatchedRes.StatusCode);
        Assert.Equal("task_domain_mismatch_wave", await LayMaLoiAsync(createMismatchedRes));

        // 2. Tạo task độc lập IT, sau đó attach vào đợt Education -> 422
        var createStandaloneRes = await PostAsync("/api/tasks", new
        {
            waveId = (long?)null,
            taskType = "Recording",
            domain = "ItTechnology",
            description = "Task độc lập IT",
            targetQty = 10,
            startDate = DateOnly.FromDateTime(DateTime.UtcNow),
            deadline = DateTimeOffset.UtcNow.AddDays(7)
        }, managerToken);
        Assert.Equal(HttpStatusCode.Created, createStandaloneRes.StatusCode);

        using var doc = JsonDocument.Parse(await createStandaloneRes.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var taskId = doc.RootElement.GetProperty("summary").GetProperty("taskId").GetInt64();

        var attachRes = await PatchAsync($"/api/tasks/{taskId}/wave", new
        {
            waveId = eduWaveId
        }, managerToken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, attachRes.StatusCode);
        Assert.Equal("task_domain_mismatch_wave", await LayMaLoiAsync(attachRes));
    }

    [Fact]
    public async Task XoaTask_DocLapChuaCoViec_ThanhCong()
    {
        var managerToken = await GetManagerTokenAsync();

        var createRes = await PostAsync("/api/tasks", new
        {
            waveId = (long?)null,
            taskType = "Recording",
            domain = "ItTechnology",
            description = "Task độc lập rảnh để xoá",
            targetQty = 5,
            startDate = DateOnly.FromDateTime(DateTime.UtcNow),
            deadline = DateTimeOffset.UtcNow.AddDays(7)
        }, managerToken);
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);

        using var doc = JsonDocument.Parse(await createRes.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var taskId = doc.RootElement.GetProperty("summary").GetProperty("taskId").GetInt64();

        // Xoá -> 204
        var deleteRes = await DeleteAsync($"/api/tasks/{taskId}", managerToken);
        Assert.Equal(HttpStatusCode.NoContent, deleteRes.StatusCode);

        // GET -> 404
        var getRes = await GetAsync($"/api/tasks/{taskId}", managerToken);
        Assert.Equal(HttpStatusCode.NotFound, getRes.StatusCode);
    }

    [Fact]
    public async Task XoaTask_DangTrongChienDich_BaoLoi409()
    {
        var managerToken = await GetManagerTokenAsync();
        var waveId = await TaoChienDichChoManagerAsync(managerToken, "ItTechnology");

        var createRes = await PostAsync("/api/tasks", new
        {
            waveId,
            taskType = "Recording",
            domain = "ItTechnology",
            description = "Task đang nằm trong đợt",
            targetQty = 5,
            startDate = DateOnly.FromDateTime(DateTime.UtcNow),
            deadline = DateTimeOffset.UtcNow.AddDays(7)
        }, managerToken);
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);

        using var doc = JsonDocument.Parse(await createRes.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var taskId = doc.RootElement.GetProperty("summary").GetProperty("taskId").GetInt64();

        // Xoá task khi còn trong đợt -> 409
        var deleteRes = await DeleteAsync($"/api/tasks/{taskId}", managerToken);
        Assert.Equal(HttpStatusCode.Conflict, deleteRes.StatusCode);
        Assert.Equal("task_in_wave", await LayMaLoiAsync(deleteRes));
    }

    [Fact]
    public async Task XoaTask_DaGiaoNguoiNhungChuaCoDuLieuNop_XoaDuoc()
    {
        var adminToken = await GetAdminTokenAsync();
        var managerToken = await GetManagerTokenAsync();
        var speakerToken = await GetSpeakerTokenAsync();
        var speakerId = await LayUserIdAsync(speakerToken);

        // 1. Admin tạo một câu mẫu (vào thẳng trạng thái Validated)
        var scriptRes = await PostAsync("/api/scripts", new
        {
            csContent = "[vi]Tôi cần [en]meeting [vi]gấp nha",
            viContent = "[vi]Tôi cần cuộc họp gấp nha",
            domain = "ItTechnology",
            alignment = new[]
            {
                new { source = "meeting", target = "cuộc họp", relation = "semantic_equivalent" }
            }
        }, adminToken);
        Assert.Equal(HttpStatusCode.Created, scriptRes.StatusCode);

        using var scriptDoc = JsonDocument.Parse(await scriptRes.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var scriptId = scriptDoc.RootElement.GetProperty("scriptId").GetString()!;

        // 2. Tạo task độc lập với targetQty = 1
        var createRes = await PostAsync("/api/tasks", new
        {
            waveId = (long?)null,
            taskType = "Recording",
            domain = "ItTechnology",
            description = "Task có người nhận",
            targetQty = 1,
            startDate = DateOnly.FromDateTime(DateTime.UtcNow),
            deadline = DateTimeOffset.UtcNow.AddDays(7)
        }, managerToken);
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);

        using var doc = JsonDocument.Parse(await createRes.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var taskId = doc.RootElement.GetProperty("summary").GetProperty("taskId").GetInt64();

        // 3. Thêm script vào task
        var addRes = await PostAsync($"/api/tasks/{taskId}/items", new { ids = new[] { scriptId } }, managerToken);
        Assert.Equal(HttpStatusCode.OK, addRes.StatusCode);

        // 4. Giao việc cho Speaker
        var assignRes = await PostAsync($"/api/tasks/{taskId}/assign", new { userIds = new[] { speakerId } }, managerToken);
        Assert.Equal(HttpStatusCode.OK, assignRes.StatusCode);

        // 5. Xoá task: lượt giao + mục công việc chỉ là sổ sách, chưa có dữ liệu nộp -> xoá cứng được
        var deleteRes = await DeleteAsync($"/api/tasks/{taskId}", managerToken);
        Assert.Equal(HttpStatusCode.NoContent, deleteRes.StatusCode);

        // 6. Task biến mất hẳn
        var getRes = await GetAsync($"/api/tasks/{taskId}", managerToken);
        Assert.Equal(HttpStatusCode.NotFound, getRes.StatusCode);
    }

    [Fact]
    public async Task XoaTaskKhoiDot_TaskDaHoanThanh_XoaDuoc()
    {
        var managerToken = await GetManagerTokenAsync();
        var waveId = await TaoChienDichChoManagerAsync(managerToken, "ItTechnology");

        var createRes = await PostAsync("/api/tasks", new
        {
            waveId,
            taskType = "Recording",
            domain = "ItTechnology",
            description = "Task đã hoàn thành vẫn xoá được",
            targetQty = 5,
            startDate = DateOnly.FromDateTime(DateTime.UtcNow),
            deadline = DateTimeOffset.UtcNow.AddDays(7)
        }, managerToken);
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);

        using var doc = JsonDocument.Parse(await createRes.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var taskId = doc.RootElement.GetProperty("summary").GetProperty("taskId").GetInt64();

        var completeRes = await PatchAsync($"/api/tasks/{taskId}", new { status = "Completed" }, managerToken);
        Assert.Equal(HttpStatusCode.OK, completeRes.StatusCode);

        var deleteRes = await DeleteAsync($"/api/waves/{waveId}/tasks/{taskId}", managerToken);
        Assert.Equal(HttpStatusCode.NoContent, deleteRes.StatusCode);

        var getRes = await GetAsync($"/api/tasks/{taskId}", managerToken);
        Assert.Equal(HttpStatusCode.NotFound, getRes.StatusCode);
    }

    [Fact]
    public async Task XoaTaskKhoiDot_TaskKhongThuocDot_Tra404VaTaskCon()
    {
        var managerToken = await GetManagerTokenAsync();
        var waveA = await TaoChienDichChoManagerAsync(managerToken, "ItTechnology");
        var waveB = await TaoChienDichChoManagerAsync(managerToken, "ItTechnology");

        var createRes = await PostAsync("/api/tasks", new
        {
            waveId = waveA,
            taskType = "Recording",
            domain = "ItTechnology",
            description = "Task thuộc đợt A",
            targetQty = 5,
            startDate = DateOnly.FromDateTime(DateTime.UtcNow),
            deadline = DateTimeOffset.UtcNow.AddDays(7)
        }, managerToken);
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);

        using var doc = JsonDocument.Parse(await createRes.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var taskId = doc.RootElement.GetProperty("summary").GetProperty("taskId").GetInt64();

        var deleteRes = await DeleteAsync($"/api/waves/{waveB}/tasks/{taskId}", managerToken);
        Assert.Equal(HttpStatusCode.NotFound, deleteRes.StatusCode);

        var getRes = await GetAsync($"/api/tasks/{taskId}", managerToken);
        Assert.Equal(HttpStatusCode.OK, getRes.StatusCode);
    }

    // ----------------------------------------------------------------- Trợ giúp

    // Đợt do Admin mở rồi giao cho manager — xem ApiTestBase.TaoDotChoManagerAsync. Để ở lớp
    // nền vì hai lớp test đã cùng vấp chỗ này, và lớp thứ ba sẽ còn vấp nữa.
    private Task<long> TaoChienDichChoManagerAsync(string managerToken, string domain = "ItTechnology")
        => TaoDotChoManagerAsync(managerToken, domain);

    private static async Task<string?> LayMaLoiAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return doc.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }
}
