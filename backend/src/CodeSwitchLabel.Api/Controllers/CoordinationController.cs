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
    /// <summary>Liệt kê báo lỗi của nhiệm vụ gốc theo trang.</summary>
    /// <remarks>status=unassigned chỉ lấy câu chưa giao. status=pending lấy cả câu đã giao đang chờ duyệt.</remarks>
    [HttpGet("reports")]
    public Task<PagedResult<ReportItem>> Reports(long id, CancellationToken ct, string status = "unassigned",
        int page = 1, int pageSize = 20) => service.Reports(id, Actor, Admin, status, page, pageSize, ct);

    /// <summary>Đổi người duyệt ghi âm trong bước Duyệt, Ghi bù hoặc Dự phòng.</summary>
    /// <remarks>
    /// Lấy expectedStage, version và reviewTaskIds từ GET coordination. Đặt scope là selected và
    /// gửi taskIds gồm các mã nhiệm vụ duyệt được chọn, hoặc dùng stage và bỏ taskIds.
    /// Mỗi phần tử reviewers gồm userId và targetQty tùy chọn, tính theo cặp và bao gồm phần đã duyệt.
    /// Ví dụ 100 cặp với 3 vòng cần 200 lượt, có thể chia 80, 70 và 50. Phần còn lại chia cho người
    /// không có targetQty. Khi thay một RV và bỏ trống mọi chỉ tiêu, người mới nhận phần còn lại
    /// của người bị thay. Các phiếu trước đó vẫn thuộc về tác giả cũ.
    /// Dùng lại requestId khi gửi lại cùng thao tác.
    /// </remarks>
    [HttpPut("coordination/reviewers")]
    public Task<CoordinationResult> ChangeReviewers(long id, ChangeReviewersRequest request,
        [FromServices] CodeSwitchLabel.Services.Abstractions.ITaskService tasks, CancellationToken ct) =>
        service.Execute(id, request, Actor, Admin, ct, tasks);

    long Actor => User.GetUserId();
    bool Admin => User.IsInRole("Admin");

    /// <summary>Đọc tiến độ gốc, việc con và phần việc còn thiếu.</summary>
    /// <remarks>
    /// Dùng ID nhiệm vụ gốc ghi âm hoặc đóng góp. Task Manager chỉ điều phối nhiệm vụ thuộc phạm vi quản lý.
    /// Lọc theo `userId`, status và stage để kiểm tra một phân công cụ thể. page từ 1 đến 1.000.000,
    /// `pageSize` từ 1 đến 200. Đối chiếu việc con đang chạy với phần thiếu trước khi giao thêm.
    /// </remarks>
    [HttpGet("coordination")]
    public Task<CoordinationPage> Get(long id, CancellationToken ct, long? userId = null, string? status = null,
        string? stage = null, int page = 1, int pageSize = 50) =>
        service.Page(id, Actor, Admin, userId, status, stage, page, pageSize, ct);

    /// <summary>Đọc hạn đóng góp và hạn kiểm duyệt.</summary>
    /// <remarks>
    /// Đọc lịch trên nhiệm vụ gốc loại Contribution. Nếu chưa đặt hạn viết, dịch vụ báo chưa thiết lập lịch.
    /// Khi đã có lịch, giữ version của lần đọc này làm căn cứ cho lần gia hạn kế tiếp.
    /// </remarks>
    [HttpGet("contribution-schedule")]
    public Task<ContributionSchedule> Schedule(long id, CancellationToken ct) =>
        service.Schedule(id, null, Actor, Admin, ct);

    /// <summary>Đặt lịch hoặc gia hạn nhiệm vụ đóng góp.</summary>
    /// <remarks>
    /// Chỉ đặt lịch cho nhiệm vụ đóng góp gốc đang thực hiện. Các mốc phải tăng dần. Với lịch đã có, chỉ được
    /// gia hạn trước khi hết hạn và phải gửi đúng version. Khi gặp 409 `stale_version`, đọc lại lịch và đối
    /// chiếu thay đổi trước khi gửi lại.
    /// </remarks>
    [HttpPut("contribution-schedule")]
    public Task<ContributionSchedule> SetSchedule(long id, ContributionSchedule request, CancellationToken ct) =>
        service.Schedule(id, request, Actor, Admin, ct);

    /// <summary>Chuyển giai đoạn theo phiên bản đang xem.</summary>
    /// <remarks>
    /// Gửi version và `expectedStage` lấy từ trạng thái vừa đọc. Nếu một trong hai đã thay đổi, trả 409
    /// `stale_stage`. Ghi âm cho phép chuyển sớm theo thứ tự Recording → Review → Retake → Reserve.
    /// Điều kiện đóng thiếu và chuyển bước của nhiệm vụ đóng góp vẫn áp dụng. Dùng
    /// lại cùng `requestId` khi gửi lại chính yêu cầu bị gián đoạn. Mã dài tối đa 128 ký tự.
    /// Nếu cùng người gửi lại đúng nội dung, hệ thống trả kết quả đã lưu. Đổi nội dung nhưng giữ mã
    /// của lần chuyển trước trên cùng nhiệm vụ sẽ gây 409 `request_id_reused`.
    /// </remarks>
    [HttpPost("advance")]
    public Task<CoordinationResult> Advance(long id, AdvanceRequest request, CancellationToken ct) =>
        service.Execute(id, request, Actor, Admin, ct);

    /// <summary>Bổ sung câu dự phòng và thay các câu lỗi chưa được cấp bù.</summary>
    /// <remarks>
    /// Chỉ dùng cho nhiệm vụ ghi âm. Gửi từ 1 đến 100.000 mã câu khác nhau, cùng lĩnh vực và phù hợp với giới
    /// hạn nguồn của nhiệm vụ. Câu được đưa vào kho Buffer. Hệ thống dùng kho này để thay các mục
    /// NeedsReplacement, giữ người được giao và đặt câu thay thế ở trạng thái Pending. Nếu không có mục cần
    /// thay, số thay thế bằng 0 dù đã bổ sung kho.
    ///
    /// Giữ nguyên `requestId` và danh sách `scriptIds` khi thử lại để nhận kết quả đã lưu.
    /// Dùng mã mới cho lần bổ sung khác. Mỗi mã dài tối đa 128 ký tự.
    /// </remarks>
    [HttpPost("reserve")]
    public Task<CoordinationResult> Reserve(long id, ReserveRequest request, CancellationToken ct) =>
        service.Execute(id, request, Actor, Admin, ct);

    /// <summary>Giao ghi bù, ghi dự phòng hoặc đóng góp bổ sung.</summary>
    /// <remarks>
    /// Gửi `kind` đúng chữ hoa, chữ thường theo giai đoạn hiện tại của nhiệm vụ cha (`coordinationStage`).
    ///
    /// - `Retake` — Ghi âm bù khi nhiệm vụ ghi âm ở giai đoạn `Retake`. Hạn giao không vượt quá `retakeUntil`.
    /// - `Reserve` — Ghi âm dự phòng khi nhiệm vụ ghi âm ở giai đoạn `Reserve`. Hạn giao không vượt quá `reserveUntil`.
    /// - `Supplement` — Đóng góp bổ sung khi nhiệm vụ không phải ghi âm ở giai đoạn `Review`. Hạn giao không vượt quá `reviewUntil`.
    ///
    /// Ví dụ bên dưới dùng `"kind": "Reserve"` để giao ghi âm dự phòng.
    ///
    /// Tên nhiệm vụ con do hệ thống đặt theo mẫu `(Ghi âm lại) {tên gốc}` cho Speaker (Retake/Reserve)
    /// hoặc `(Đóng góp bổ sung) {tên gốc}` cho Supplement. Nhiệm vụ duyệt đi kèm có tiền tố
    /// `(Duyệt lại ghi âm)` hoặc `(Duyệt đóng góp bổ sung)`; nhiệm vụ câu báo lỗi có tiền tố `(Câu báo lỗi)`.
    ///
    /// Hạn giao phải sau thời điểm hiện tại. Mỗi Speaker phải hoạt động, chỉ xuất hiện một
    /// lần và có chỉ tiêu dương. Tổng giao không vượt phần thiếu. Nếu gặp 409 `item_unavailable`, tải lại các
    /// câu chưa giao và chưa chờ duyệt rồi lập phân công mới.
    ///
    /// Thành công trả 201 với đường dẫn nhiệm vụ con trong header Location. Khi mất phản hồi, gửi lại
    /// cùng nội dung và `requestId` (tối đa 128 ký tự) để lấy kết quả trước đó mà không tạo thêm việc.
    /// </remarks>
    [HttpPost("children")]
    [ProducesResponseType<CoordinationResult>(201)]
    public async Task<ActionResult<CoordinationResult>> Children(long id, ChildRequest request, CancellationToken ct)
    {
        var result = await service.Execute(id, request, Actor, Admin, ct);
        return Created($"/api/tasks/{result.ChildTaskIds.Single()}", result);
    }

    /// <summary>Giao nhiều phần độc lập trong một giao dịch. Mã nhiệm vụ con theo thứ tự gửi.</summary>
    /// <remarks>Mỗi phần giao cho một Speaker và tạo một nhiệm vụ con riêng. Dùng version từ GET coordination và gửi lại đúng requestId khi thử lại. Nếu một phần lỗi, máy chủ hủy toàn bộ lần giao. Thu hồi từng phần chưa nộp bằng POST /api/tasks/{childId}/cancel.</remarks>
    [HttpPost("children/split")]
    public Task<CoordinationResult> Split(long id, SplitChildrenRequest request, CancellationToken ct)
        => service.Execute(id, request, Actor, Admin, ct);

    /// <summary>Chốt thiếu chỉ tiêu ở bước cuối sau khi duyệt hết bài đã nộp.</summary>
    /// <remarks>Chỉ dùng ở Reserve của nhiệm vụ ghi âm hoặc Review của nhiệm vụ đóng góp. Gửi lý do, giai đoạn, version và requestId. Cần xử lý hết bài chờ duyệt và thu hồi phần giao còn mở trước khi chốt.</remarks>
    [HttpPost("close-short")]
    public Task<CoordinationResult> CloseShort(long id, CloseShortRequest request, CancellationToken ct)
        => service.Execute(id, request, Actor, Admin, ct);
}
