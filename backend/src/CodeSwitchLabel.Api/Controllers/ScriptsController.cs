using CodeSwitchLabel.Repositories.Persistence;
using CodeSwitchLabel.Repositories.Enums;
using CodeSwitchLabel.Services.Implementations;
using System.ComponentModel.DataAnnotations;
using CodeSwitchLabel.Api.Infrastructure;
using CodeSwitchLabel.Repositories.Repositories;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeSwitchLabel.Api.Controllers;

/// <summary>
/// Kho câu. Mỗi mục là một CẶP CÂU: bản chen tiếng Anh (cs) và bản thuần Việt tương đương (ve),
/// kèm nhãn [vi]/[en] đánh dấu từng đoạn ngôn ngữ.
/// </summary>
[ApiController]
[Route("api/scripts")]
[Tags(ApiTags.Scripts)]
[Authorize]
public class ScriptsController(
    IScriptService scriptService, IScriptImportJobService importJobs,
    ILabelingService labelingService, IWaveRepository waves, CodeSwitchLabelDbContext db) : ControllerBase
{
    /// <summary>Tìm kiếm, lọc theo trạng thái và chủ đề, có phân trang.</summary>
    /// <remarks>
    /// Từ khoá tìm trên cả hai câu của cặp.
    ///
    /// `?sort=` nhận `scriptId`, `createdAt`, `domain`, `status`; `?dir=asc|desc`
    /// (mặc định `asc`). Bỏ trống `sort` thì ra mới nhất trước — tức `sort=createdAt` + `dir=desc`.
    ///
    /// Tìm bằng một đoạn ngắn của bản CS hoặc VI rồi đối chiếu domain và `scriptId`. Khi cần kiểm tra nhãn
    /// chi tiết, mở đúng cặp từ kết quả tìm kiếm.
    /// </remarks>
    [SharedRead]
    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<ScriptListItemDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<ScriptListItemDto>>> Search(
        [FromQuery] ScriptSearchRequest request, CancellationToken ct)
        => Ok(await scriptService.SearchAsync(request, ct));

    /// <summary>Đối chiếu một trang câu đã duyệt, chỉ báo khác biệt và không ghi lại nhãn.</summary>
    /// <remarks>
    /// Bắt đầu với page=1 để kiểm tra tối đa sáu câu đã được reviewer duyệt. Mỗi lần gọi sử dụng hạn mức AI.
    /// Đọc differences để xem từ và nhãn đề xuất. Nếu checked=false thì câu chưa có kết quả và cần thử lại.
    /// Khi hasNext=true, tăng page thêm một để tiếp tục kiểm tra.
    /// </remarks>
    [HttpPost("audit-labels")]
    [Authorize(Roles = "Admin")]
    public async Task<PagedResult<LabelingPipeline.AuditResult>> AuditLabels(
        [FromServices] LabelingPipeline pipeline, [FromQuery, Range(1, 100000)] int page, CancellationToken ct)
    {
        var scripts = await scriptService.SearchAsync(new ScriptSearchRequest
        {
            Status = ScriptStatus.Validated, ReviewedOnly = true,
            Page = page, PageSize = 6, Sort = "scriptId", Dir = "asc"
        }, ct);
        var items = await pipeline.AuditAsync(
            scripts.Items.Select(s => (s.ScriptId, s.CsContent, s.ViPlain)).ToArray(), ct);
        return new(items, scripts.Page, scripts.PageSize, scripts.Total);
    }

    /// <summary>Chi tiết một cặp câu, kèm bản đã bỏ nhãn, alignment và lịch sử duyệt nội dung.</summary>
    /// <remarks>
    /// Trả cả hai phiên bản câu (cs và vi) kèm nhãn ngôn ngữ và alignment từng đoạn.
    /// Trả 404 nếu câu không tồn tại.
    ///
    /// Đọc hai bản cùng alignment để xác định từ tiếng Anh và phần tương ứng trong câu thuần Việt. Giữ
    /// `scriptId` khi chuyển sang chỉnh sửa hoặc duyệt.
    /// </remarks>
    [SharedRead]
    [HttpGet("{id}")]
    [ProducesResponseType(typeof(ScriptDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ScriptDetailDto>> Get(string id, CancellationToken ct)
        => Ok(await scriptService.GetAsync(id, ct));

    /// <summary>Admin thêm tay một cặp câu — vào thẳng trạng thái đã duyệt kèm lượt duyệt tự động.</summary>
    /// <remarks>
    /// Cả hai câu phải có nhãn ngôn ngữ, ví dụ:
    /// `[vi]Em nên [en]scan [vi]tài liệu này` và `[vi]Em nên quét tài liệu này`.
    ///
    /// Hệ thống đếm số từ tiếng Anh từ nhãn — con số này đi vào **chữ số đầu của mã câu**
    /// nên phải nằm trong khoảng 1..9. Câu thuần Việt không được có nhãn [en] nào.
    ///
    /// Gửi cặp thô qua `csRaw`/`viRaw` thì backend tự gán nhãn và bỏ qua `alignment`.
    ///
    /// Kiểm tra thứ tự các đoạn đã gắn nhãn trên cả hai câu trước khi tạo. Dùng ID trả về tra lại cặp và đối
    /// chiếu alignment đã lưu.
    /// </remarks>
    [HttpPost]
    [Authorize(Roles = "Admin,TaskManager")]
    [ProducesResponseType(typeof(ScriptDetailDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<ScriptDetailDto>> Create(
        [FromBody] CreateScriptRequest request, CancellationToken ct)
    {
        var created = await scriptService.CreateAsync(request, User.GetUserId(), ct);
        return CreatedAtAction(nameof(Get), new { id = created.ScriptId }, created);
    }

    /// <summary>Đóng góp một cặp câu mới — dành cho Speaker.</summary>
    /// <remarks>
    /// Câu vào trạng thái **chờ duyệt nội dung**, khác với `POST /api/scripts` của Admin (vào thẳng đã duyệt).
    ///
    /// Trùng việc với `POST /api/speaker/scripts/contribute`; đường kia vẫn chạy nên frontend
    /// đang gọi nó không phải sửa.
    ///
    /// Reviewer **không** dùng đường này: người vừa viết câu vừa duyệt câu là xung đột vai, cùng
    /// lý do hệ thống cấm tự duyệt bản ghi của chính mình. Màn hình duyệt câu đóng góp của
    /// Reviewer nằm ở `GET /api/reviewer/contributions`.
    ///
    /// Gửi cặp đã gắn nhãn (`csContent`/`viContent`/`alignment`) hoặc cặp thô
    /// (`csRaw`/`viRaw`); với cặp thô, backend tự gán nhãn và bỏ qua `alignment` gửi kèm.
    ///
    /// Theo dõi trạng thái bằng `scriptId` sau khi gửi. Chờ duyệt nội dung trước khi dùng câu cho nhiệm vụ
    /// thu âm.
    /// </remarks>
    [HttpPost("contribute")]
    [Authorize(Roles = "Speaker")]
    [ProducesResponseType(typeof(ScriptDetailDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<ScriptDetailDto>> Contribute(
        [FromBody] CreateScriptRequest request, CancellationToken ct)
    {
        var created = await scriptService.ContributeAsync(request, User.GetUserId(), ct);
        return CreatedAtAction(nameof(Get), new { id = created.ScriptId }, created);
    }

    // shortcut: Admin-only vì mỗi lần gọi có thể tốn quota LLM và chưa có UI nào cần cho role khác,
    // mở lại kèm rate limit theo user khi có UI cho Speaker.
    /// <summary>Gợi ý nhãn vi/en và liên kết từ tương ứng cho một cặp câu cs/vi.</summary>
    /// <remarks>
    /// Admin gửi văn bản thô trong `csRaw` và `viRaw`. Phản hồi chứa cặp câu đã gắn nhãn và dữ liệu `alignment` để kiểm tra trước khi lưu.
    ///
    /// Kiểm tra từng cặp từ và nghĩa trong kết quả, đặc biệt từ có nhiều nghĩa. Dùng nội dung đã rà soát khi
    /// gọi thao tác tạo câu.
    /// </remarks>
    [HttpPost("auto-label")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(LabeledPair), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<LabeledPair>> AutoLabel(
        [FromBody] AutoLabelRequest request, CancellationToken ct)
        => Ok(await labelingService.AutoLabelAsync(
            request.CsRaw.Trim(), request.ViRaw.Trim(), ct));

    /// <summary>Admin sửa nội dung một cặp câu đang chờ duyệt hoặc đã sẵn sàng — sửa bao nhiêu lần cũng được.</summary>
    /// <remarks>
    /// Khác `POST /api/scripts/{id}/review` với `action: Edited`: đường đó **sửa xong là duyệt luôn**,
    /// câu chuyển sang đã duyệt và không sửa tiếp được. Đường này chỉ đổi nội dung và **giữ nguyên
    /// trạng thái**, nên câu đã sẵn sàng vẫn sửa được mà không phải duyệt lại.
    ///
    /// Ba thứ không đổi được vì chúng nằm trong mã câu: **số từ tiếng Anh**, **chủ đề** và
    /// **quan hệ Anh–Việt**. Muốn đổi thì loại câu này rồi tạo cặp mới.
    ///
    /// - **409 `script_not_pending`** — câu đã bị loại hoặc đã ngừng dùng.
    /// - **409 `script_already_recorded`** — đã có bản ghi âm, sửa sẽ làm transcript lệch với âm thanh.
    /// - **422 `en_word_count_locked`** / **`relation_locked`** — bản sửa đổi thứ nằm trong mã câu.
    ///
    /// Chọn thao tác này khi chỉ cần sửa nội dung và vẫn muốn giữ câu trong quy trình chờ duyệt. Mở lại chi
    /// tiết để kiểm tra trạng thái sau khi lưu.
    /// </remarks>
    [HttpPut("{id}")]
    [Authorize(Roles = "Admin,TaskManager")]
    [ProducesResponseType(typeof(ScriptDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<ScriptDetailDto>> UpdatePending(
        string id, [FromBody] UpdateScriptContentRequest request, CancellationToken ct)
        => Ok(await scriptService.UpdatePendingAsync(id, request, ct));

    /// <summary>Nhập hàng loạt câu từ file .json hoặc .txt.</summary>
    /// <remarks>
    /// File **.json**: mỗi phần tử gồm `id`, `domain`, `cs_transcript`,
    /// `vi_equivalent` và `alignment`. Có thể gửi thêm trường `Domain` để áp dụng
    /// một chủ đề đang hoạt động cho toàn bộ file; nếu bỏ trống, chủ đề trong từng câu được dùng.
    ///
    /// File **.txt**: mỗi cặp đúng hai dòng không rỗng — dòng đầu là câu trộn Việt–Anh,
    /// dòng sau là câu thuần Việt tương đương; mỗi câu kết thúc bằng dấu chấm. Dòng trống
    /// bị bỏ qua. Không giới hạn số cặp riêng cho file TXT; giới hạn kích thước request là 20 MB.
    /// Bắt buộc gửi kèm trường `Domain`.
    /// Luật gán nhãn trước: từ ASCII là tiếng Việt khi là hư từ quen thuộc hoặc có trong từ
    /// điển âm tiết Việt không dấu và cũng xuất hiện trong câu thuần Việt; nghĩa lấy bằng cách
    /// đối chiếu các từ chung của hai câu (có thể nhiều từ, ví dụ `email` → `thư điện tử`);
    /// đoạn không đối chiếu được thì lấy theo vị trí, cặp vẫn thiếu nghĩa sau khi gán nhãn sẽ bị bỏ qua.
    /// Có cấu hình LLM (OpenAI-compatible) thì chỉ gọi LLM cho cặp mà luật để trống nghĩa hoặc
    /// báo hai câu lệch nghĩa; LLM lỗi hoặc trả kết quả không đọc được thì giữ kết quả luật.
    /// Cặp nào gán nhãn hỏng bị bỏ qua, không làm hỏng cả file: luật lỗi có mã
    /// `invalid_text_format`/`invalid_language_tags`.
    ///
    /// Mã câu **được sinh lại** theo đúng quy tắc của database: giữ ý nghĩa ba chữ số đầu
    /// (số từ tiếng Anh, chủ đề, quan hệ Anh–Việt) rồi cấp số thứ tự mới.
    ///
    /// Câu hỏng **không làm hỏng cả file**: phần hợp lệ vẫn được nhập, phần bị loại nằm trong
    /// `skipped` kèm lý do.
    ///
    /// Câu nhập vào **vào thẳng trạng thái đã duyệt** kèm một lượt duyệt `Accepted` tự động của
    /// người nhập. Admin vẫn sửa được về sau bằng `PUT /api/scripts/{id}` (trạng thái giữ nguyên),
    /// hoặc loại bằng `POST /api/scripts/{id}/review` với `action: Rejected`.
    ///
    /// Dùng khi muốn nhận kết quả nhập ngay trong lần gọi. Kiểm tra các mục bị báo lỗi trước khi nhập lại để
    /// tránh gửi trùng những câu đã được ghi nhận.
    /// </remarks>
    [HttpPost("import")]
    [Authorize(Roles = "Admin,TaskManager")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(20 * 1024 * 1024)]
    [ProducesResponseType(typeof(ImportResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<ImportResultDto>> Import(
        [FromForm] ImportScriptsForm form, CancellationToken ct)
    {
        // [Required] trên form đã chặn trường hợp không đính kèm file. Tên file có thể rỗng khi client
        // gửi phần multipart không kèm filename, nên đặt sẵn một tên thay thế: cột file_name không nhận NULL.
        var file = form.File!;
        var fileName = string.IsNullOrWhiteSpace(file.FileName) ? "import.json" : file.FileName;

        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (ext is not (".json" or ".txt" or ""))
        {
            return UnprocessableEntity(new ProblemDetails
            {
                Status = StatusCodes.Status422UnprocessableEntity,
                Title = $"File {fileName} không phải JSON hoặc TXT.",
                Type = "https://codeswitchlabel.local/errors/invalid_file_type",
                Extensions =
                {
                    ["code"] = "invalid_file_type",
                    ["traceId"] = HttpContext.TraceIdentifier
                }
            });
        }

        if (file.Length == 0)
        {
            return UnprocessableEntity(new ProblemDetails
            {
                Status = StatusCodes.Status422UnprocessableEntity,
                Title = "File rỗng, không có gì để nhập.",
                Type = "https://codeswitchlabel.local/errors/empty_file",
                Extensions =
                {
                    ["code"] = "empty_file",
                    ["traceId"] = HttpContext.TraceIdentifier
                }
            });
        }

        if (ext == ".txt" && string.IsNullOrWhiteSpace(form.Domain))
        {
            return UnprocessableEntity(new ProblemDetails
            {
                Status = StatusCodes.Status422UnprocessableEntity,
                Title = "File .txt cần chọn chủ đề đang hoạt động.",
                Type = "https://codeswitchlabel.local/errors/domain_required",
                Extensions =
                {
                    ["code"] = "domain_required",
                    ["traceId"] = HttpContext.TraceIdentifier
                }
            });
        }

        await using var stream = file.OpenReadStream();

        // Cập nhật số lượng và gắn câu vào đợt trong cùng transaction nhập kho.
        long? waveId = form.WaveId;
        int? bufferQty = form.BufferQty;
        if (waveId.HasValue) await EnsureImportAccessAsync(waveId.Value, ct);

        var result = ext == ".txt"
            ? await scriptService.ImportRawAsync(stream, fileName, User.GetUserId(), form.Domain!, waveId, ct, form.BatchName, bufferQty: bufferQty)
            : await scriptService.ImportAsync(
                stream, fileName, User.GetUserId(), waveId, ct, form.BatchName, form.Domain, bufferQty: bufferQty);
        if (result.Imported == 0) return UnprocessableEntity(result);

        return Ok(result);
    }

    /// <summary>Đưa tệp câu vào hàng đợi nhập dữ liệu.</summary>
    /// <remarks>
    /// Tải lên tệp JSON hoặc TXT bằng multipart/form-data. Tệp TXT cần có mã chủ đề đang hoạt động. Phản hồi 202 chứa `jobId` để theo dõi tiến độ trong khi tác vụ chạy nền.
    ///
    /// Giữ `jobId` ngay khi nhận phản hồi. Nếu tải lại trang, tra danh sách job gần đây trước khi gửi lại
    /// cùng tệp.
    /// </remarks>
    [HttpPost("import/jobs")]
    [Authorize(Roles = "Admin,TaskManager")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(20 * 1024 * 1024)]
    [ProducesResponseType(typeof(ScriptImportJobDto), StatusCodes.Status202Accepted)]
    public async Task<ActionResult<ScriptImportJobDto>> EnqueueImport(
        [FromForm] ImportScriptsForm form, CancellationToken ct)
    {
        var file = form.File!;
        var fileName = string.IsNullOrWhiteSpace(file.FileName) ? "import.json" : file.FileName;
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (ext is not (".json" or ".txt" or ""))
            return UnprocessableEntity(new ProblemDetails
            {
                Status = StatusCodes.Status422UnprocessableEntity,
                Title = $"File {fileName} không phải JSON hoặc TXT.",
                Type = "https://codeswitchlabel.local/errors/invalid_file_type"
            });
        if (file.Length == 0)
            return UnprocessableEntity(new ProblemDetails
            {
                Status = StatusCodes.Status422UnprocessableEntity,
                Title = "File rỗng, không có gì để nhập.",
                Type = "https://codeswitchlabel.local/errors/empty_file"
            });
        if (ext == ".txt" && string.IsNullOrWhiteSpace(form.Domain))
            return UnprocessableEntity(new ProblemDetails
            {
                Status = StatusCodes.Status422UnprocessableEntity,
                Title = "File .txt cần chọn chủ đề đang hoạt động.",
                Type = "https://codeswitchlabel.local/errors/domain_required"
            });

        if (form.WaveId.HasValue) await EnsureImportAccessAsync(form.WaveId.Value, ct);

        await using var stream = file.OpenReadStream();
        var job = await importJobs.EnqueueAsync(stream, fileName, User.GetUserId(), form.BatchName,
            form.Domain, form.WaveId, form.BufferQty, ct);
        return AcceptedAtAction(nameof(GetImportJob), new { jobId = job.JobId }, job);
    }

    private async Task EnsureImportAccessAsync(long waveId, CancellationToken ct)
    {
        var wave = await waves.GetAsync(waveId, ct)
            ?? throw new NotFoundException("wave_not_found", $"Không tìm thấy chiến dịch #{waveId}.");
        if (!User.IsInRole("Admin") && wave.AssignedTo != User.GetUserId())
            throw new ForbiddenException("wave_not_owned", "Bạn chỉ được nhập câu vào đợt mình phụ trách.");
    }

    /// <summary>Liệt kê các tác vụ nhập dữ liệu gần đây của tôi.</summary>
    /// <remarks>
    /// Trả tối đa 20 tác vụ do tài khoản hiện tại gửi, mới nhất trước, kèm trạng thái, tiến độ và mã batch nếu đã có.
    ///
    /// Đối chiếu thời điểm gửi và tên tệp để xác định lần nhập cần xem. Với nhiều lần gửi cùng tên, dùng
    /// `jobId` để phân biệt.
    /// </remarks>
    [HttpGet("import/jobs")]
    [Authorize(Roles = "Admin,TaskManager")]
    [ProducesResponseType(typeof(IReadOnlyList<ScriptImportJobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ScriptImportJobDto>>> ListImportJobs(CancellationToken ct) =>
        Ok(await importJobs.ListAsync(User.GetUserId(), ct));

    /// <summary>Xem tiến độ và kết quả của một tác vụ nhập dữ liệu.</summary>
    /// <remarks>
    /// Truyền `jobId` trả về lúc gửi tệp. Dùng endpoint này để kiểm tra trạng thái, số câu đã xử lý, lỗi hoặc kết quả nhập khi có. Trả 404 nếu tác vụ không thuộc tài khoản hiện tại hoặc không tồn tại.
    ///
    /// Đọc trạng thái cuối và số câu thực sự nhập được. Khi kết quả có mã lô, mở chi tiết lô để đối chiếu
    /// danh sách câu.
    /// </remarks>
    [HttpGet("import/jobs/{jobId:long}")]
    [Authorize(Roles = "Admin,TaskManager")]
    [ProducesResponseType(typeof(ScriptImportJobDetailDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ScriptImportJobDetailDto>> GetImportJob(long jobId, CancellationToken ct) =>
        Ok(await importJobs.GetAsync(jobId, User.GetUserId(), ct));

    /// <summary>Danh sách batch đã nhập, mới nhất trước.</summary>
    /// <remarks>
    /// `?sort=` nhận `batchId`, `createdAt`, `fileName`, `scriptCount`.
    ///
    /// Lọc và chọn `batchId` theo lần nhập cần đối soát. Phân biệt mã lô dữ liệu với mã job dùng để theo dõi
    /// tác vụ nền.
    /// </remarks>
    [SharedRead]
    [HttpGet("import/batches")]
    [Authorize(Roles = "Admin,TaskManager")]
    [ProducesResponseType(typeof(PagedResult<ImportBatchDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<ImportBatchDto>>> ListBatches(
        [FromQuery] PageRequest request, CancellationToken ct)
        => Ok(await scriptService.ListBatchesAsync(request, ct));

    /// <summary>Chi tiết một batch: file, số câu nhập được, danh sách mã câu.</summary>
    /// <remarks>
    /// Trả danh sách mã câu của batch kèm trạng thái từng câu (đã duyệt, lỗi, chờ duyệt).
    /// Trả 404 nếu batch không tồn tại.
    ///
    /// Đối chiếu trạng thái từng câu trước khi duyệt cả lô. Với lô lớn, chuyển sang danh sách scripts phân
    /// trang để đọc nội dung.
    /// </remarks>
    [SharedRead]
    [HttpGet("import/batches/{batchId:long}")]
    [Authorize(Roles = "Admin,TaskManager")]
    [ProducesResponseType(typeof(ImportBatchDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ImportBatchDetailDto>> GetBatch(long batchId, CancellationToken ct)
        => Ok(await scriptService.GetBatchAsync(batchId, ct));

    /// <summary>Xuất CSV tất cả câu trong lô nhập khớp bộ lọc.</summary>
    /// <remarks>Truyền mã lô nhập và các bộ lọc query, group giống danh sách câu. Tệp CSV UTF-8 chứa tất cả kết quả phù hợp, không phụ thuộc page và pageSize.</remarks>
    [HttpGet("import/batches/{batchId:long}/scripts.csv")]
    [Authorize(Roles = "Admin,TaskManager")]
    [Produces("text/csv")]
    public Task ExportImportScripts(long batchId, [FromQuery] BatchScriptQuery filter, CancellationToken ct)
        => BatchCsv.WriteAsync(db, Response, $"import-{batchId}", filter,
            page => scriptService.GetBatchScriptsAsync(batchId, page, ct), ct);

    /// <summary>Danh sách câu trong một batch, kèm trạng thái kho và lịch sử xử lý.</summary>
    /// <remarks>
    /// Truyền mã batch nhập để tra cứu các cặp câu theo trang. Trả 404 nếu batch không tồn tại.
    ///
    /// Giữ nguyên `batchId` và điều kiện lọc khi chuyển trang. Dùng `scriptId` của dòng cần xử lý để mở chi
    /// tiết cặp câu.
    /// </remarks>
    [SharedRead]
    [HttpGet("import/batches/{batchId:long}/scripts")]
    [Authorize(Roles = "Admin,TaskManager")]
    [ProducesResponseType(typeof(PagedResult<ImportBatchScriptDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PagedResult<ImportBatchScriptDto>>> GetBatchScripts(
        long batchId, [FromQuery] BatchScriptQuery request, CancellationToken ct)
        => Ok(await scriptService.GetBatchScriptsAsync(batchId, request, ct));

    /// <summary>Gộp câu sẵn sàng của nhiều đợt nhập cùng chủ đề thành một đợt mới.</summary>
    /// <remarks>
    /// Admin gửi ít nhất hai mã batch trong `batchIds` và tên lô mới trong `batchName`. Phản hồi 201 chứa thông tin batch vừa tạo.
    ///
    /// Đối chiếu các mã nguồn trước khi gộp, sau đó kiểm tra số câu và tên lô đích. Dùng mã lô mới cho các
    /// thao tác tiếp theo.
    /// </remarks>
    [HttpPost("import/batches/merge")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(ImportBatchDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<ImportBatchDto>> MergeBatches(
        [FromBody] MergeImportBatchesRequest request, CancellationToken ct)
    {
        var merged = await scriptService.MergeBatchesAsync(request, User.GetUserId(), ct);
        return CreatedAtAction(nameof(GetBatch), new { batchId = merged.BatchId }, merged);
    }

    /// <summary>Chấp nhận hàng loạt câu đang chờ duyệt của một batch nhập.</summary>
    /// <remarks>
    /// Bodyless, chỉ Admin. Người gọi là người duyệt của từng lượt `Accepted`; dùng luồng duyệt
    /// hiện có nên vẫn giữ chủ đề, hàng đợi, lịch sử duyệt và trạng thái câu.
    /// Trả 200 kèm batchId, số câu đã duyệt và danh sách câu không được duyệt (lý do);
    /// các câu đã duyệt KHÔNG bị rollback khi câu khác bị chặn.
    /// Trả 404 batch_not_found nếu batch không tồn tại.
    ///
    /// Chỉ áp dụng sau khi đã kiểm tra toàn bộ phần cần duyệt. Nếu một câu cần sửa hoặc từ chối riêng, xử lý
    /// câu đó bằng thao tác review trước.
    /// </remarks>
    [HttpPost("import/batches/{batchId:long}/validate")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(BatchValidateResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<BatchValidateResultDto>> ValidateBatch(
        long batchId, CancellationToken ct)
        => Ok(await scriptService.ValidateBatchAsync(batchId, User.GetUserId(), ct));

    /// <summary>Duyệt nội dung một cặp câu: chấp nhận, sửa, hoặc từ chối.</summary>
    /// <remarks>
    /// Đây là use case "Review Text". Mỗi lượt duyệt ghi thành một dòng lịch sử riêng.
    /// Chỉ **Admin** và **Reviewer** gọi được; Speaker báo lỗi hoặc đề xuất sửa câu qua
    /// `POST /api/speaker/scripts/{scriptId}/proposals`.
    ///
    /// - **Edited** — bắt buộc gửi **cả hai** câu đã sửa; lược đồ chỉ cho sửa theo cặp.
    ///   Số từ tiếng Anh không được đổi vì nó nằm trong mã câu.
    /// - **Rejected** — bắt buộc `errorReasonCode` lấy từ `GET /api/script-error-reasons`.
    ///   Câu bị loại thì mọi task đang chờ thu câu đó cũng mất mục ấy.
    ///
    /// Cặp câu đã có bản ghi âm thì **không sửa nội dung được nữa**.
    ///
    /// Chọn quyết định theo nội dung đã kiểm tra. Khi cần sửa và chấp nhận trong cùng lượt, dùng Edited. Đối
    /// chiếu lịch sử sau khi chốt để tránh gửi lặp.
    /// </remarks>
    [HttpPost("{id}/review")]
    [Tags(ApiTags.TextReview)]
    [Authorize(Roles = "Admin,Reviewer")]
    [ProducesResponseType(typeof(ScriptDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<ScriptDetailDto>> Review(
        string id, [FromBody] ReviewScriptRequest request, CancellationToken ct)
        => Ok(await scriptService.ReviewAsync(id, User.GetUserId(), request, ct));

    /// <summary>Xoá cứng một câu đang chờ duyệt hoặc đã sẵn sàng.</summary>
    /// <remarks>
    /// Nhận câu `PendingValidation` và `Validated`; câu đã bị loại/ngừng dùng trả
    /// **409 `script_not_pending`**. Câu đã có bản ghi âm trả **409 `script_already_recorded`** —
    /// trường hợp đó dùng `POST /api/recordings/{id}/discard-pair` để xoá mềm cả câu lẫn audio.
    ///
    /// Xoá cứng kéo theo lịch sử duyệt, đề xuất và mục trong task của câu; dữ liệu không khôi phục được.
    ///
    /// Kiểm tra trạng thái và các dữ liệu đang tham chiếu câu trước khi xóa. Nếu chỉ cần tạm ngừng sử dụng và
    /// muốn giữ khả năng phục hồi, xem thao tác deactivate.
    /// </remarks>
    [HttpDelete("{id}")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(string id, CancellationToken ct)
    {
        await scriptService.DeletePendingAsync(id, ct);
        return NoContent();
    }

    /// <summary>Ngừng dùng một câu (xoá mềm).</summary>
    /// <remarks>
    /// Câu chuyển sang `Deactivated` và tự rút khỏi mọi hàng đợi. Chỉ nhận câu đang
    /// `PendingValidation` hoặc `Validated`; câu đã có bản ghi âm trả **409 `script_already_recorded`**
    /// vì phải dùng `discard-pair` để đánh dấu audio bị loại.
    ///
    /// Giữ `scriptId` để có thể tìm lại câu đã ngừng dùng. Sau khi xử lý, kiểm tra các hàng đợi liên quan
    /// trước khi giao câu thay thế.
    /// </remarks>
    [HttpPost("{id}/deactivate")]
    [Authorize(Roles = "Admin,TaskManager")]
    [ProducesResponseType(typeof(ScriptDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ScriptDetailDto>> Deactivate(string id, CancellationToken ct)
        => Ok(await scriptService.DeactivateAsync(id, ct));

    /// <summary>Khôi phục câu đã bị loại/ngừng dùng về chờ duyệt nội dung.</summary>
    /// <remarks>
    /// Chỉ nhận câu đang `Deactivated`; câu đã có bản ghi âm trả 409. Câu được khôi phục về
    /// `PendingValidation` để Reviewer duyệt lại nội dung.
    ///
    /// Kiểm tra trạng thái trả về sau khi kích hoạt lại. Nếu câu còn cần duyệt nội dung, hoàn tất bước đó
    /// trước khi đưa vào gói thu.
    /// </remarks>
    [HttpPost("{id}/reactivate")]
    [Authorize(Roles = "Admin,TaskManager")]
    [ProducesResponseType(typeof(ScriptDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ScriptDetailDto>> Reactivate(string id, CancellationToken ct)
        => Ok(await scriptService.ReactivateAsync(id, ct));
}

public class ImportScriptsForm
{
    [Required(ErrorMessage = "Chưa đính kèm file JSON hoặc TXT.")]
    public IFormFile? File { get; set; }

    /// <summary>Tên hiển thị riêng của lô; để trống thì dùng tên file.</summary>
    [StringLength(200)]
    public string? BatchName { get; set; }

    /// <summary>Bắt buộc với file .txt; file .json dùng để ghi đè chủ đề của toàn file.</summary>
    public string? Domain { get; set; }

    /// <summary>Chiến dịch gắn cho câu nhập; null = nhập độc lập, không thuộc đợt nào.</summary>
    public long? WaveId { get; set; }

    /// <summary>Số câu dự phòng thêm vào đợt khi bài bị từ chối (chỉ dùng khi gửi WaveId).</summary>
    [Range(0, 10_000)]
    public int? BufferQty { get; set; }
}
