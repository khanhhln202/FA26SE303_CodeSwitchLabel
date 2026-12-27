using CodeSwitchLabel.Api.Infrastructure;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeSwitchLabel.Api.Controllers;

/// <summary>Quản lý Free Batch — câu đã duyệt, chưa ghi âm và chưa thuộc task ghi âm chạy.</summary>
/// <remarks>Chỉ Task Manager và Admin được gọi. Free Batch dùng để Task Manager chia lô câu cho Speaker tự chọn.</remarks>
[ApiController]
[Route("api/free-batches")]
[Tags(ApiTags.RecordingBatches)]
[Authorize(Roles = "TaskManager,Admin")]
public class FreeBatchesController(IFreeBatchService freeBatches) : ControllerBase
{
    /// <summary>Danh sách Free Batch và số câu hiện còn sẵn sàng giao.</summary>
    /// <remarks>
    /// Lọc theo trạng thái và phân trang để giới hạn số lô cần kiểm tra.
    ///
    /// Dùng danh sách để chọn lô nguồn. Trước khi gộp hoặc giao, mở chi tiết lô để kiểm tra các câu còn khả
    /// dụng.
    /// </remarks>
    [SharedRead]
    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<FreeBatchDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<FreeBatchDto>>> List(
        [FromQuery] PageRequest request,
        [FromQuery] string? status,
        CancellationToken ct)
        => Ok(await freeBatches.SearchAsync(request, status, ct));

    /// <summary>Câu Speaker đóng góp ngoài task, đã được duyệt và còn sẵn sàng theo chủ đề.</summary>
    /// <remarks>
    /// Danh sách gồm các câu có thể giao ghi âm, phân trang theo chủ đề.
    ///
    /// Chọn chủ đề của nhiệm vụ dự kiến rồi đối chiếu nội dung từng cặp. Chỉ tính câu còn khả dụng vào số
    /// lượng có thể giao.
    /// </remarks>
    [SharedRead]
    [HttpGet("contribution-pool")]
    [ProducesResponseType(typeof(PagedResult<FreeBatchScriptDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<FreeBatchScriptDto>>> ContributionPool(
        [FromQuery] ContributionPoolQuery query, CancellationToken ct)
        => Ok(await freeBatches.GetContributionPoolAsync(query, ct));

    /// <summary>Liệt kê kho câu tự do theo từng chủ đề.</summary>
    /// <remarks>
    /// Mỗi chủ đề đang hoạt động có số câu sẵn sàng, đã vào task, đã có bản ghi, đang bị khóa, chờ duyệt hoặc có nguồn Free Batch.
    ///
    /// So sánh số câu sẵn sàng với chỉ tiêu dự kiến. Khi cần xem vì sao một câu bị loại khỏi nguồn giao, mở
    /// danh sách chi tiết theo domain.
    /// </remarks>
    [SharedRead]
    [HttpGet("domain-pools")]
    [ProducesResponseType(typeof(IReadOnlyList<DomainPoolDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<DomainPoolDto>>> DomainPools(CancellationToken ct)
        => Ok(await freeBatches.GetDomainPoolsAsync(ct));

    /// <summary>Danh sách câu trong kho tự do của một Domain.</summary>
    /// <remarks>
    /// Truyền mã chủ đề để xem câu có phân trang. Mỗi câu có nội dung cs/vi, nguồn và cờ cho biết câu sẵn sàng giao hoặc đang chờ duyệt.
    ///
    /// Dùng thông tin nguồn để phân biệt câu cùng chủ đề đến từ các lô khác nhau. Chỉ đưa mã câu có thể giao
    /// vào danh sách lựa chọn.
    /// </remarks>
    [SharedRead]
    [HttpGet("domain-pools/{domain}/scripts")]
    [ProducesResponseType(typeof(PagedResult<FreeBatchScriptDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<FreeBatchScriptDto>>> DomainPoolScripts(
        string domain, [FromQuery] PageRequest request, CancellationToken ct)
        => Ok(await freeBatches.GetDomainPoolScriptsAsync(domain, request, ct));

    /// <summary>Danh sách kho câu theo từng Task đóng góp.</summary>
    /// <remarks>
    /// Trả tổng số câu và số câu theo từng trạng thái sử dụng. Task Manager thấy các task mình tạo hoặc phụ trách. Admin thấy toàn bộ.
    ///
    /// Chọn task nguồn theo mã nhiệm vụ và đối chiếu số câu khả dụng của từng task trước khi tổng hợp nhu
    /// cầu.
    /// </remarks>
    [HttpGet("task-pools")]
    [ProducesResponseType(typeof(IReadOnlyList<TaskPoolDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<TaskPoolDto>>> TaskPools(CancellationToken ct)
        => Ok(await freeBatches.GetTaskPoolsAsync(User.GetUserId(), User.IsInRole("Admin"), ct));

    /// <summary>Danh sách câu thuộc kho của một Task đóng góp.</summary>
    /// <remarks>
    /// Trả nội dung cs/vi và trạng thái sẵn sàng giao của từng câu, có phân trang. Trả 404 nếu task đóng góp không tồn tại hoặc nằm ngoài phạm vi của người gọi.
    ///
    /// Giữ `taskId` của kho nguồn khi chuyển trang. Khi câu đã đổi trạng thái từ lúc tải danh sách, làm mới
    /// trang trước khi giao.
    /// </remarks>
    [HttpGet("task-pools/{taskId:long}/scripts")]
    [ProducesResponseType(typeof(PagedResult<FreeBatchScriptDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PagedResult<FreeBatchScriptDto>>> TaskPoolScripts(
        long taskId, [FromQuery] PageRequest request, CancellationToken ct)
        => Ok(await freeBatches.GetTaskPoolScriptsAsync(taskId, request, User.GetUserId(), User.IsInRole("Admin"), ct));

    /// <summary>Chi tiết câu trong Free Batch, giữ mã và nguồn gốc của từng script.</summary>
    /// <remarks>
    /// Trả chi tiết lô và trạng thái sẵn sàng của các câu. Trả 404 nếu Free Batch không tồn tại.
    ///
    /// Đối chiếu thông tin nguồn và lượng câu còn dùng được trước khi chọn lô. Tra danh sách scripts nếu cần
    /// kiểm tra từng cặp.
    /// </remarks>
    [SharedRead]
    [HttpGet("{id:long}")]
    [ProducesResponseType(typeof(FreeBatchDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<FreeBatchDto>> Get(long id, CancellationToken ct)
        => Ok(await freeBatches.GetAsync(id, ct));

    /// <summary>Câu trong Free Batch, có phân trang.</summary>
    /// <remarks>
    /// Truyền mã Free Batch để xem nội dung cs/vi, nguồn và trạng thái sẵn sàng của từng câu trong lô.
    ///
    /// Kiểm tra cả hai bản câu và nguồn của từng `scriptId`. Dùng ID của lô trên URL để mở đúng trang khi
    /// nhiều lô trùng tên.
    /// </remarks>
    [SharedRead]
    [HttpGet("{id:long}/scripts")]
    [ProducesResponseType(typeof(PagedResult<FreeBatchScriptDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PagedResult<FreeBatchScriptDto>>> GetScripts(
        long id, [FromQuery] PageRequest request, CancellationToken ct)
        => Ok(await freeBatches.GetScriptsAsync(id, request, ct));

    /// <summary>Tạo Free Batch từ các câu đã duyệt, chưa ghi âm và chưa thuộc task ghi âm đang chạy.</summary>
    /// <remarks>
    /// Câu phải đã duyệt nội dung, chưa thuộc task ghi âm nào đang chạy.
    ///
    /// Tra trạng thái câu ngay trước khi tạo lô. Khi có câu vừa được đưa vào nhiệm vụ khác, cập nhật danh
    /// sách nguồn và chọn lại các câu phù hợp.
    /// </remarks>
    [HttpPost("/api/admin/free-batches")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(FreeBatchDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<FreeBatchDto>> Create(
        [FromBody] CreateFreeBatchRequest request, CancellationToken ct)
    {
        var batch = await freeBatches.CreateAsync(request, User.GetUserId(), ct);
        return CreatedAtAction(nameof(Get), new { id = batch.FreeBatchId }, batch);
    }

    /// <summary>Gộp các Free Batch và Wave đã hoàn thành; chỉ câu cùng chủ đề còn sẵn sàng được chuyển.</summary>
    /// <remarks>
    /// Gửi ít nhất hai nguồn tổng cộng trong `batchIds` và `waveIds`. Chi tiết lô mới lưu mã nguồn để tra lịch sử.
    ///
    /// Tách mã lô và mã đợt theo đúng hai danh sách nguồn. Sau khi gộp, dùng ID trả về để kiểm tra lô đích và
    /// truy vết các nguồn của nó.
    /// </remarks>
    [HttpPost("/api/admin/free-batches/merge")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(FreeBatchDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<FreeBatchDto>> Merge(
        [FromBody] MergeFreeBatchesRequest request, CancellationToken ct)
    {
        var batch = await freeBatches.MergeAsync(request, User.GetUserId(), ct);
        return CreatedAtAction(nameof(Get), new { id = batch.FreeBatchId }, batch);
    }

}
