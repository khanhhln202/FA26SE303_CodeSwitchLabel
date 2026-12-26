using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace CodeSwitchLabel.Api.Infrastructure;

/// <summary>Bổ sung chú thích dùng chung sau khi đọc XML, kể cả các trường multipart.</summary>
public sealed class ApiFieldGuide : IDocumentFilter
{
    private static readonly Dictionary<string, string> Fields = new(StringComparer.OrdinalIgnoreCase)
    {
        ["action"] = "Thao tác cần thực hiện theo trạng thái hiện tại.",
        ["alignment"] = "Liên kết các phần tương ứng giữa hai bản câu.",
        ["apiKey"] = "Khóa truy cập của nhà cung cấp. Chỉ dùng khóa thử nghiệm.",
        ["appliedViContent"] = "Nội dung tiếng Việt thực tế sau khi xử lý đề xuất.",
        ["assignedToUserId"] = "ID người nhận từ danh sách người có thể phân công.",
        ["assignments"] = "Danh sách phân công theo người nhận.",
        ["audio"] = "Chọn tệp âm thanh của đúng câu và biến thể đang thu.",
        ["autoFill"] = "Tự bổ sung câu từ kho khi bật.",
        ["batchIds"] = "ID các lô nguồn cần xử lý.",
        ["batchName"] = "Tên hiển thị của lô câu.",
        ["birthPlace"] = "Nơi sinh của người đọc.",
        ["birthYear"] = "Năm sinh theo bốn chữ số.",
        ["bufferQty"] = "Số lượng dự phòng ngoài chỉ tiêu.",
        ["checklistResults"] = "Kết quả từng tiêu chí theo checklist đang dùng.",
        ["checklistVersion"] = "Phiên bản checklist dùng khi đánh giá.",
        ["comment"] = "Nhận xét kèm thao tác.",
        ["completed"] = "Trạng thái hoặc số lượng đã hoàn tất theo kiểu dữ liệu.",
        ["consentAccepted"] = "Xác nhận đã đồng ý với văn bản được chỉ định.",
        ["consentVersion"] = "Phiên bản văn bản lấy từ GET /api/consent.",
        ["contribution"] = "Thông tin đóng góp câu.",
        ["count"] = "Số lượng mục trong phạm vi đang xét.",
        ["credential"] = "Thông tin xác thực từ Google Sign-In.",
        ["csContent"] = "Câu code-switching có phần tiếng Anh.",
        ["csRaw"] = "Bản code-switching gốc trước xử lý.",
        ["currentPassword"] = "Mật khẩu hiện tại của tài khoản đăng nhập.",
        ["datasetName"] = "Tên bộ dữ liệu để tra cứu khi xuất.",
        ["days"] = "Số ngày trong khoảng xét.",
        ["deadline"] = "Hạn hoàn thành nhiệm vụ.",
        ["decision"] = "Quyết định xử lý của người duyệt.",
        ["description"] = "Mô tả bổ sung cho đối tượng.",
        ["document"] = "Chọn tệp văn bản đồng thuận theo yêu cầu của thao tác.",
        ["domain"] = "Mã lĩnh vực từ GET /api/config/topics.",
        ["domains"] = "Danh sách lĩnh vực áp dụng.",
        ["editedViContent"] = "Câu tiếng Việt đã chỉnh sửa khi duyệt.",
        ["email"] = "Địa chỉ email của tài khoản.",
        ["endpoint"] = "Địa chỉ dịch vụ của nhà cung cấp.",
        ["errorReasonCode"] = "Mã lỗi câu từ GET /api/script-error-reasons.",
        ["examples"] = "Các ví dụ minh họa.",
        ["expectedStage"] = "Giai đoạn dự kiến. Đọc lại trạng thái trước khi chuyển bước.",
        ["file"] = "Chọn tệp cục bộ theo định dạng nêu trong hướng dẫn.",
        ["fileFormat"] = "Định dạng metadata ưu tiên của bản phát hành. Tệp ZIP luôn chứa cả manifest.json và metadata.csv.",
        ["finalReviewUntil"] = "Hạn kết thúc lượt duyệt cuối.",
        ["freeBatchIds"] = "ID lô từ kho tự do.",
        ["fromUserId"] = "ID người đang giữ phần việc cần chuyển.",
        ["fullName"] = "Họ tên hiển thị trên hồ sơ.",
        ["gender"] = "Giới tính trong hồ sơ người đọc.",
        ["id"] = "Định danh của đối tượng trong schema này.",
        ["isEnabled"] = "Bật hoặc tắt cấu hình.",
        ["items"] = "Các phần tử của danh sách. Mở schema phần tử để xem chi tiết.",
        ["kind"] = "Loại đối tượng trong nghiệp vụ.",
        ["major"] = "Chuyên ngành của người đọc.",
        ["model"] = "Tên model do nhà cung cấp hỗ trợ.",
        ["name"] = "Tên hiển thị của đối tượng.",
        ["occupation"] = "Nghề nghiệp của người đọc.",
        ["password"] = "Mật khẩu tài khoản. Không dùng thông tin thật trong ví dụ chia sẻ.",
        ["phone"] = "Số điện thoại liên hệ.",
        ["proposedViContent"] = "Bản tiếng Việt đề nghị thay thế.",
        ["provider"] = "Nhà cung cấp model.",
        ["province"] = "Tỉnh hoặc thành phố của người đọc.",
        ["recording"] = "Thông tin bản ghi âm.",
        ["recordingIds"] = "ID các bản ghi từ danh sách ghi âm.",
        ["recordingUntil"] = "Hạn nộp bản ghi âm.",
        ["region"] = "Vùng miền của người đọc.",
        ["rejectionReasonCodes"] = "Các mã từ GET /api/rejection-reasons.",
        ["relation"] = "Quan hệ giữa các đối tượng được liên kết.",
        ["requestId"] = "Mã nhận diện yêu cầu để đối chiếu khi xử lý.",
        ["reserveScriptIds"] = "ID các câu dự phòng.",
        ["reserveUntil"] = "Hạn của giai đoạn dự phòng.",
        ["retakeUntil"] = "Hạn nộp lại bản ghi.",
        ["review"] = "Thông tin đánh giá.",
        ["reviewerId"] = "ID tài khoản Reviewer được phân công.",
        ["reviewTaskId"] = "ID nhiệm vụ duyệt.",
        ["reviewUntil"] = "Hạn hoàn thành đánh giá.",
        ["role"] = "Vai trò phân quyền của tài khoản.",
        ["schedule"] = "Lịch các giai đoạn của nhiệm vụ.",
        ["scriptId"] = "Mã cặp câu từ danh sách câu hoặc gói được giao.",
        ["scriptIds"] = "Danh sách mã cặp câu.",
        ["segments"] = "Các đoạn của video theo mốc thời gian.",
        ["sentenceVariant"] = "Chọn CodeSwitching cho câu xen tiếng Anh hoặc PureVietnamese cho câu thuần Việt.",
        ["signatureDataUrl"] = "Dữ liệu chữ ký dạng data URL.",
        ["speakerIds"] = "ID các tài khoản Speaker.",
        ["speakerProfile"] = "Hồ sơ người đọc.",
        ["stage"] = "Giai đoạn trong quy trình xử lý.",
        ["startDate"] = "Ngày bắt đầu khoảng xét.",
        ["status"] = "Trạng thái tại thời điểm truy vấn.",
        ["targetQty"] = "Chỉ tiêu cần hoàn thành.",
        ["taskId"] = "ID nhiệm vụ từ danh sách nhiệm vụ trong phạm vi được phép.",
        ["taskScriptId"] = "ID liên kết nhiệm vụ và câu, phân biệt với scriptId.",
        ["taskScriptIds"] = "Danh sách ID liên kết nhiệm vụ và câu.",
        ["taskType"] = "Loại công việc cần giao.",
        ["timeoutSeconds"] = "Thời gian chờ tối đa tính bằng giây.",
        ["title"] = "Tiêu đề hiển thị.",
        ["type"] = "Loại dữ liệu hoặc thao tác theo schema.",
        ["value"] = "Giá trị tương ứng với khóa cấu hình.",
        ["version"] = "Phiên bản của tài nguyên.",
        ["viContent"] = "Câu thuần Việt tương ứng.",
        ["videoAssignments"] = "Phân công xử lý theo video.",
        ["videos"] = "Danh sách video nguồn.",
        ["viRaw"] = "Câu thuần Việt gốc trước xử lý.",
        ["waveId"] = "Mã đợt thu thập từ danh sách đợt.",
        ["waveIds"] = "Các mã đợt thu thập.",
        ["waveName"] = "Tên hiển thị của đợt thu thập.",
        ["withoutBatch"] = "Lọc dữ liệu chưa gắn lô.",
        ["writeUntil"] = "Hạn đóng góp văn bản.",
        ["accessToken"] = "JWT dùng cho Authorize. Không chia sẻ giá trị này.",
        ["expiresAt"] = "Thời điểm hết hiệu lực.",
        ["userId"] = "Mã tài khoản.",
        ["speakerId"] = "Mã tài khoản người đọc.",
        ["recordingId"] = "Mã bản ghi âm dùng khi tra cứu hoặc duyệt.",
        ["audioUrl"] = "URL nghe bản ghi có thời hạn.",
        ["audioUrlExpiresAt"] = "Thời điểm cần xin lại URL nghe.",
        ["qcPassed"] = "Kết quả kiểm tra chất lượng tự động.",
        ["qcIssues"] = "Các lỗi cần xem trước khi thu lại.",
        ["qcMetrics"] = "Chỉ số đo chất lượng âm thanh.",
        ["durationSec"] = "Thời lượng tính bằng giây.",
        ["page"] = "Số trang hiện tại.",
        ["pageSize"] = "Số mục tối đa mỗi trang.",
        ["total"] = "Tổng số mục trong phạm vi truy vấn.",
        ["totalPages"] = "Tổng số trang theo kích thước trang.",
        ["hasNext"] = "Còn trang kế tiếp khi giá trị là true.",
        ["createdAt"] = "Thời điểm tạo.",
        ["updatedAt"] = "Thời điểm cập nhật gần nhất.",
        ["reviewedAt"] = "Thời điểm duyệt.",
        ["jobId"] = "Mã tác vụ nền để tra cứu tiến độ.",
        ["batchId"] = "Mã lô dữ liệu.",
        ["csPlain"] = "Câu xen tiếng Anh dạng văn bản thuần.",
        ["viPlain"] = "Câu tiếng Việt dạng văn bản thuần.",
    };

    public void Apply(OpenApiDocument document, DocumentFilterContext context)
    {
        if (document.Components?.Schemas != null)
            foreach (var schema in document.Components.Schemas.Values)
                Describe(schema);

        // Các $ref có thể chưa được liên kết với tài liệu ở thời điểm filter chạy.
        IOpenApiSchema? Resolve(IOpenApiSchema? schema) =>
            schema is OpenApiSchemaReference reference && reference.Reference.Id is { } id &&
            document.Components?.Schemas?.TryGetValue(id, out var target) == true ? target : schema;

        foreach (var path in document.Paths.Values)
        foreach (var operation in path.Operations!.Values)
        {
            var body = Resolve(operation.RequestBody?.Content?.Values.FirstOrDefault()?.Schema);
            body = Resolve(body?.Items) ?? body;
            Describe(body);
            if (body?.Properties is { Count: > 0 } properties)
            {
                var rows = properties.Select(pair =>
                {
                    var field = Resolve(pair.Value) ?? pair.Value;
                    var required = body.Required?.Contains(pair.Key) == true ? "Có" : "—";
                    var hint = field.Description ?? Fields.GetValueOrDefault(pair.Key) ?? "Xem Schema";
                    var rules = new List<string>();
                    if (field.Format != null) rules.Add(field.Format);
                    if (field.MinLength != null) rules.Add($"ít nhất {field.MinLength} ký tự");
                    if (field.MaxLength != null) rules.Add($"tối đa {field.MaxLength} ký tự");
                    if (field.Enum is { Count: > 0 })
                        rules.Add(string.Join(", ", field.Enum.Select(v => $"`{v}`")));
                    if (rules.Count > 0) hint += " (" + string.Join(", ", rules) + ")";
                    return $"| `{pair.Key}` | {required} | {Cell(hint)} |";
                });
                operation.Description += "\n\n**Dữ liệu gửi** (— = schema không đánh dấu bắt buộc)\n\n" +
                    "| Trường | Bắt buộc | Ý nghĩa và giới hạn |\n|---|---|---|\n" + string.Join("\n", rows);
            }

            foreach (var (code, value) in operation.Responses!)
            {
                if (!code.StartsWith('2') || value is not OpenApiResponse response ||
                    response.Content?.TryGetValue("application/json", out var json) != true) continue;
                var schema = Resolve(json?.Schema);
                var result = Resolve(schema?.Items) ?? schema;
                if (result?.Properties is not { Count: > 0 } output) continue;
                var hints = output.Where(p => !string.IsNullOrWhiteSpace(p.Value.Description))
                    .Select(p => $"- `{p.Key}` — {p.Value.Description}").ToArray();
                if (hints.Length > 0)
                    response.Description += "\n\n" + string.Join("\n", hints);
            }
        }
    }

    private static string Cell(string text) => text.ReplaceLineEndings(" ").Replace("|", "\\|");

    private static void Describe(IOpenApiSchema? schema)
    {
        if (schema?.Properties == null) return;
        foreach (var (name, property) in schema.Properties)
            if (property is OpenApiSchema field && Fields.TryGetValue(name, out var hint))
                field.Description ??= hint;
    }
}
