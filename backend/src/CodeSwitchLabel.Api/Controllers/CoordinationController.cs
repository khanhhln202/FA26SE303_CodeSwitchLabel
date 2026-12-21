using CodeSwitchLabel.Api.Infrastructure;
using CodeSwitchLabel.Services.Dtos;
using CodeSwitchLabel.Services.WorkTasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeSwitchLabel.Api.Controllers;

/// <summary>Điều phối theo mã nhiệm vụ trên URL. Dùng GET coordination để kiểm tra phần việc còn thiếu trước và sau mỗi lần giao bù.</summary>
[ApiController, Route("api/tasks/{id:long}"), Tags(ApiTags.Coordination), Authorize(Roles = "TaskManager,Admin")]
public class CoordinationController(CoordinationService service) : ControllerBase
{
    long Actor => User.GetUserId();
    bool Admin => User.IsInRole("Admin");

    /// <summary>Đọc tiến độ gốc, việc con và phần việc còn thiếu.</summary>
    [HttpGet("coordination")]
    public Task<CoordinationPage> Get(long id, CancellationToken ct, long? userId = null, string? status = null,
        string? stage = null, int page = 1, int pageSize = 50) =>
        service.Page(id, Actor, Admin, userId, status, stage, page, pageSize, ct);

    /// <summary>Đọc hạn đóng góp và hạn kiểm duyệt.</summary>
    [HttpGet("contribution-schedule")]
    public Task<ContributionSchedule> Schedule(long id, CancellationToken ct) =>
        service.Schedule(id, null, Actor, Admin, ct);

    /// <summary>Đặt lịch hoặc gia hạn nhiệm vụ đóng góp.</summary>
    [HttpPut("contribution-schedule")]
    public Task<ContributionSchedule> SetSchedule(long id, ContributionSchedule request, CancellationToken ct) =>
        service.Schedule(id, request, Actor, Admin, ct);

    /// <summary>Chuyển giai đoạn theo phiên bản đang xem.</summary>
    [HttpPost("advance")]
    public Task<CoordinationResult> Advance(long id, AdvanceRequest request, CancellationToken ct) =>
        service.Execute(id, request, Actor, Admin, ct);

    /// <summary>Bổ sung câu dự phòng và thay các câu lỗi chưa được cấp bù.</summary>
    [HttpPost("reserve")]
    public Task<CoordinationResult> Reserve(long id, ReserveRequest request, CancellationToken ct) =>
        service.Execute(id, request, Actor, Admin, ct);

    /// <summary>Giao ghi bù, ghi dự phòng hoặc đóng góp bổ sung.</summary>
    [HttpPost("children")]
    [ProducesResponseType<CoordinationResult>(201)]
    public async Task<ActionResult<CoordinationResult>> Children(long id, ChildRequest request, CancellationToken ct)
    {
        var result = await service.Execute(id, request, Actor, Admin, ct);
        return Created($"/api/tasks/{result.ChildTaskIds.Single()}", result);
    }
}
