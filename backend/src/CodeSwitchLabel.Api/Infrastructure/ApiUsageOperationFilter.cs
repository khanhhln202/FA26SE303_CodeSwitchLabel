using System.Text.Json;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;
using static CodeSwitchLabel.Api.Infrastructure.ApiRequestExamples;

namespace CodeSwitchLabel.Api.Infrastructure;

/// <summary>Gắn hướng dẫn thử API và ví dụ đầu vào khi tạo OpenAPI. Giá trị mẫu chỉ phục vụ Swagger UI, không đặt mặc định cho model binding.</summary>
public sealed class ApiUsageOperationFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        var path = "/" + context.ApiDescription.RelativePath;
        var steps = new List<string>();
        if (operation.Security is not { Count: 0 })
            steps.Add("Đăng nhập tại `POST /api/auth/login`, dán `accessToken` vào **Authorize**. Nếu gặp 401, đăng nhập lại. Nếu gặp 403, kiểm tra quyền và phạm vi được giao.");
        else
            steps.Add("Có thể gọi trực tiếp, không cần JWT.");

        foreach (var parameter in operation.Parameters?.OfType<OpenApiParameter>() ?? [])
        {
            var name = parameter.Name!;
            var key = name.ToLowerInvariant();
            var (hint, sample) = Parameter(path, key);
            parameter.Description ??= hint;
            // Không tự bật các bộ lọc tùy chọn hoặc thay đổi hành vi mặc định.
            if (parameter.Required || key is "page" or "pagesize")
                parameter.Example = JsonSerializer.SerializeToNode(sample);
        }

        var body = operation.RequestBody?.Content;
        if (body != null)
        {
            foreach (var (type, media) in body)
            {
                if (type == "multipart/form-data")
                {
                    foreach (var (field, property) in media.Schema?.Properties ?? new Dictionary<string, IOpenApiSchema>())
                    {
                        if (property is not OpenApiSchema schema || schema.Format == "binary") continue;
                        schema.Example = JsonSerializer.SerializeToNode(field switch
                        {
                            "WaveName" => "Thu âm giáo dục", "BatchName" => "Lô giáo dục",
                            "Domain" => Domain, "ScriptId" => Script, "Version" => "v1",
                            "TaskId" or "WaveId" or "AssignedToUserId" => 101,
                            "TargetQty" => 10, "BufferQty" => 0, "SignatureDataUrl" => "", _ => (object?)null
                        });
                    }
                    continue;
                }
                object? example = media.Schema switch
                {
                    OpenApiSchemaReference reference => Get(reference.Reference.Id),
                    { Items: OpenApiSchemaReference item } => new[] { Get(item.Reference.Id) },
                    { Type: JsonSchemaType.Boolean } => true,
                    _ => null
                };
                media.Example = JsonSerializer.SerializeToNode(example);
            }

            steps.Add(body.ContainsKey("multipart/form-data")
                ? "Chọn **Try it out**, điền các trường và chọn tệp trên máy. Xóa các giá trị tùy chọn không dùng."
                : "Chọn **Try it out** và sửa JSON mẫu theo dữ liệu thử nghiệm. Nếu gặp 400, kiểm tra trường bắt buộc và kiểu dữ liệu.");
            if (path == "/api/recordings")
                steps.Add("Lấy ScriptId từ GET /api/speaker/scripts/next và TaskId từ activeTasks của GET /api/speaker/progress. Xóa TaskId khi thu tự do.");
            if (path == "/api/auth/consent")
                steps.Add("Lấy Version từ GET /api/consent rồi chọn bản PDF đã ký trong document.");
            if (path.StartsWith("/api/scripts/import") || path == "/api/waves/import")
                steps.Add("Chọn Domain từ GET /api/config/topics. Nếu gắn đợt, tra WaveId tại GET /api/waves. Tra người phụ trách tại GET /api/users.");
            if (body.Values.FirstOrDefault()?.Schema is OpenApiSchemaReference request)
            {
                var hint = BodyHint(request.Reference.Id);
                if (hint != null && !SharesEndpoint(operation.Description, hint)) steps.Add(hint);
            }
        }
        else if (operation.Parameters?.Count > 0)
            steps.Add("Chọn **Try it out**, thay giá trị minh họa trong Parameters. Có thể bỏ trống các bộ lọc tùy chọn.");
        else
            steps.Add("Chọn **Try it out**. Không cần nhập tham số.");

        if (context.ApiDescription.HttpMethod != "GET")
            steps.Add("Kiểm tra dữ liệu và đối tượng đích trước khi nhấn **Execute** trên môi trường thử nghiệm.");
        else
            steps.Add("Nhấn **Execute** và đối chiếu mã HTTP với bảng Responses.");

        DescribeResponses(operation, path);
        operation.Description += "\n\n**Cách thử**\n\n" +
            string.Join("\n", steps.Select((step, i) => $"{i + 1}. {step}"));
    }

    // Chú thích của action được ưu tiên nếu đã chỉ rõ API lấy dữ liệu đầu vào.
    private static bool SharesEndpoint(string? remarks, string hint)
    {
        var routes = hint.Split('`').Where(part => part.StartsWith("GET /api/", StringComparison.Ordinal)).ToArray();
        return routes.Length > 0 && routes.All(route => remarks?.Contains(route, StringComparison.Ordinal) == true);
    }

    static string? BodyHint(string? schema) => schema switch
    {
        "ApproveCombinedSourceVideoReviewRequest" => "Đối chiếu từng câu trả lời với `GET /api/reviewer/source-videos/checklist` trước khi duyệt.",
        "RejectAudioRequest" or "DiscardPairRequest" => "Lấy mã lý do tại `GET /api/rejection-reasons`.",
        "CreateDatasetRequest" or "ExportSpeakerDataRequest" => "Chọn mã bản ghi từ `GET /api/admin/recordings`, mã người nói từ `GET /api/users/speakers` hoặc mã đợt từ `GET /api/waves`.",
        "AssignTaskRequest" or "SetTaskAssignmentsRequest" or "AssignTextBatchRequest" => "Tra người nhận tại `GET /api/tasks/assignable-users` theo taskType. Dùng userId của người phù hợp.",
        "SetTaskVideosRequest" or "AssignSourceVideoReviewerRequest" => "Tra video tại `GET /api/tasks/assignable-videos` và người duyệt tại `GET /api/tasks/assignable-users?taskType=Video`.",
        "CreateFreeBatchRequest" or "AddTaskItemsRequest" => "Lấy scriptId từ `GET /api/scripts` hoặc mã bản ghi phù hợp với nhiệm vụ duyệt.",
        "MergeImportBatchesRequest" => "Lấy batchId từ `GET /api/scripts/import/batches`.",
        "MergeFreeBatchesRequest" or "FillWaveScriptsRequest" or "MergeWavesRequest" => "Tra mã lô tại `GET /api/free-batches` và mã đợt tại `GET /api/waves`.",
        "AttachTaskRequest" => "Dùng waveId từ `GET /api/waves`.",
        "AssignWaveRequest" => "Dùng userId của Task Manager từ `GET /api/users`.",
        "ResolveProposalRequest" => "Chọn nhiệm vụ duyệt từ `GET /api/reviewer/tasks`.",
        "RecordConsentRequest" or "RegisterSpeakerRequest" => "Đọc `GET /api/consent`. Chỉ xác nhận khi tự nguyện đồng ý và dùng chữ ký thật của bạn nếu cần.",
        "LoginRequest" => "Thay email và mật khẩu mẫu bằng thông tin tài khoản thử nghiệm.",
        "LlmSave" or "LlmEntry" or "KeyUpdate" => "Thay thông tin mẫu bằng cấu hình thử nghiệm. Không gửi khóa thật tới địa chỉ minh họa.",
        "CreateTaskRequest" or "CreateContributionReviewTasksRequest" or "CreateRecordingReviewTasksRequest" or "CreateRecordingTaskRequest" or "RecordingSchedule" => "Điều chỉnh ngày bắt đầu và các hạn theo lịch thực tế. Tra mã đợt tại `GET /api/waves` nếu cần.",
        "CreateScriptRequest" or "CreateWaveFromDomainPoolRequest" or "CreateWaveRequest" or "SetDomainsRequest" => "Chọn chủ đề hiện có tại `GET /api/config/topics`.",
        _ => null
    };

    static (string, object) Parameter(string path, string key) => key switch
    {
        "id" when path.Contains("/datasets/") => ("datasetId từ GET /api/datasets.", 101),
        "id" when path.Contains("/recordings/") => ("recordingId từ lịch sử thu âm, GET /api/reviewer/recordings/next hoặc GET /api/admin/recordings theo quyền.", Recording),
        "id" when path.Contains("/scripts/") => ("scriptId từ GET /api/scripts.", Script),
        "id" when path.Contains("/llm/") => ("items[].id từ GET /api/llm/configs.", ModelId),
        "id" when path.Contains("/proposals/") => ("Mã đề xuất từ GET /api/reviewer/proposals.", 101),
        "id" when path.Contains("/source-videos/") => ("Mã video từ phản hồi khi gửi video, danh sách quản lý hoặc GET /api/reviewer/source-videos/next.", 101),
        "id" when path.Contains("/free-batches/") => ("Mã lô từ GET /api/free-batches.", 101),
        "id" when path.Contains("/recording-batches/") => ("Mã lô từ GET /api/admin/recording-batches.", 101),
        "id" when path.Contains("/users/") => ("userId từ GET /api/users.", 101),
        "id" when path.Contains("/waves/") => ("waveId từ GET /api/waves.", 101),
        "waveid" when path.Contains("/speaker/") => ("waveId từ GET /api/speaker/rounds/current hoặc upcoming.", 101),
        "waveid" => ("Mã đợt từ GET /api/waves.", 101),
        "taskid" when path.Contains("/speaker/") => ("Mã nhiệm vụ được giao từ activeTasks của GET /api/speaker/progress.", 101),
        "id" or "taskid" when path.Contains("/reviewer/") => ("Mã nhiệm vụ từ GET /api/reviewer/tasks.", 101),
        "id" or "taskid" => ("Mã nhiệm vụ từ GET /api/tasks.", 101),
        "itemid" => ("Mã mục từ items của GET /api/tasks/{id}.", Script),
        "scriptid" => ("Mã câu từ danh sách câu của task hoặc GET /api/speaker/scripts/next.", Script),
        "segmentid" => ("Mã đoạn trong kết quả GET /api/reviewer/source-videos/next.", 101),
        "sourcevideoid" => ("Mã video được giao.", 101),
        "userid" or "speakerid" or "managerid" or "assigneeid" => ("Mã người dùng từ danh sách người nhận hoặc GET /api/users.", 101),
        "jobid" => ("Mã công việc do POST /api/scripts/import/jobs trả về.", 101),
        "batchid" or "importbatchid" => ("Mã lô từ GET /api/scripts/import/batches.", 101),
        "key" => ("Khóa từ GET /api/config.", "text_review.batch_size"),
        "code" or "domain" => ("Chủ đề từ GET /api/config/topics.", Domain),
        "version" => ("Phiên bản văn bản từ GET /api/consent.", "1"),
        "page" => ("Số trang, bắt đầu từ 1.", 1),
        "pagesize" => ("Số mục trong một trang.", 10),
        "tasktype" => ("Loại nhiệm vụ cần tra cứu.", "Recording"),
        "dir" => ("Chiều sắp xếp asc hoặc desc.", "asc"),
        "sort" => ("Tên trường sắp xếp được API hỗ trợ.", ""),
        "keyword" or "search" => ("Từ khóa tìm kiếm.", ""),
        "from" or "to" => ("Mốc thời gian ISO 8601 kèm múi giờ.", ""),
        "count" or "limit" or "top" => ("Số kết quả cần lấy.", 10),
        "status" => ("Lọc theo trạng thái.", ""),
        "includeaudio" => ("Đưa âm thanh vào tệp xuất.", false),
        "includeinactive" => ("Bao gồm cả dữ liệu đã ngừng hoạt động.", false),
        "activeonly" => ("Chỉ lấy dữ liệu đang hoạt động.", true),
        "onlyreviewable" => ("Chỉ lấy các mục có thể duyệt.", true),
        "kind" => ("Lọc theo loại đề xuất hoặc loại mục.", ""),
        "category" => ("Lọc theo nhóm lý do.", ""),
        "type" => ("Chọn contribution hoặc report.", "contribution"),
        "freepoolonly" => ("Chỉ lấy câu trong kho tự do.", true),
        "random" => ("Chọn ngẫu nhiên.", false),
        "stage" => ("Bước duyệt video.", "Transcript"),
        "groupby" => ("Tiêu chí nhóm các mục cần duyệt.", ""),
        "exclude" => ("Danh sách mã câu cần bỏ qua.", new[] { Script }),
        "assignableonly" => ("Chỉ lấy các mục có thể phân công.", true),
        "includeitems" => ("Trả kèm danh sách mục của nhiệm vụ.", true),
        "overdue" => ("Lọc theo tình trạng quá hạn.", false),
        "includeoverdue" => ("Bao gồm cả nhiệm vụ đã quá hạn.", true),
        "warehouseonly" => ("Chỉ lấy video đủ điều kiện trong kho.", true),
        "role" => ("Lọc người dùng theo vai trò.", "Speaker"),
        "autofill" => ("Tự thêm câu đủ điều kiện vào nhiệm vụ mới.", true),
        _ => ("Tham số tùy chọn.", "")
    };

    static OpenApiResponse JsonResponse(string description, object example) => new()
    {
        Description = description,
        Content = new Dictionary<string, OpenApiMediaType>
        {
            ["application/json"] = new() { Example = JsonSerializer.SerializeToNode(example) }
        }
    };

    static void DescribeResponses(OpenApiOperation operation, string path)
    {
        if (path is "/health" or "/ready")
        {
            var ready = path == "/ready";
            operation.Responses!["200"] = JsonResponse("Dịch vụ sẵn sàng.",
                ready ? new { status = "ok" } : new { status = "ok", utc = "2030-05-01T00:00:00Z" });
            operation.Responses["503"] = ready
                ? JsonResponse("Kiểm tra database hoặc storage.", new { status = "unavailable", dependency = "storage" })
                : new OpenApiResponse { Description = "Không kết nối được PostgreSQL." };
        }
        if (path == "/api/llm/configs")
            operation.Responses!["200"] = JsonResponse("Phiên bản cấu hình hiện tại.",
                new { version = 1, source = "Database", items = new[] { new { id = ModelId, name = "Máy chủ thử nghiệm", hasKey = true } } });

        if (operation.Security is not { Count: 0 })
        {
            operation.Responses!.TryAdd("401", new OpenApiResponse());
            operation.Responses.TryAdd("403", new OpenApiResponse());
        }
        foreach (var (code, value) in operation.Responses!)
        {
            if (value is not OpenApiResponse response) continue;
            if (response.Content?.Values.Any(m => m.Schema?.Format == "binary") == true)
            {
                var mime = path.Contains("consent") ? "application/pdf" : "application/zip";
                response.Content = new Dictionary<string, OpenApiMediaType> { [mime] = response.Content.Values.First() };
                response.Description = "Tải tệp bằng Download file.";
                continue;
            }
            if (path == "/api/auth/login" && code == "200" &&
                response.Content?.TryGetValue("application/json", out var json) == true && json != null)
            {
                json.Example = JsonSerializer.SerializeToNode(new
                {
                    accessToken = "<JWT minh họa, thay bằng token từ Execute>",
                    expiresAt = "2030-05-01T12:00:00Z",
                    user = new { userId = 101, email = "minhanh@example.com", fullName = "Minh Anh", role = "Speaker", hasSpeakerProfile = true }
                });
            }
            // Ưu tiên nội dung riêng từ XML và các phản hồi được khai báo ở trên.
            if (!string.IsNullOrWhiteSpace(response.Description) && int.TryParse(code, out var status) &&
                response.Description != Microsoft.AspNetCore.WebUtilities.ReasonPhrases.GetReasonPhrase(status) &&
                response.Description != "Success") continue;
            response.Description = code switch
            {
                "200" when path == "/api/auth/login" => "Dùng accessToken để Authorize rồi gọi GET /api/auth/me.",
                "201" when path == "/api/recordings" => "Đã lưu. Kiểm tra qcPassed, qcIssues và take trước khi chuyển câu. Nếu QC thất bại, bản ghi chưa vào hàng đợi duyệt.",
                "200" => $"Thành công. {operation.Summary}",
                "201" => "Đã tạo tài nguyên.",
                "204" => "Thành công, không có nội dung trả về.",
                "400" => "Đối chiếu kiểu dữ liệu, trường bắt buộc và giới hạn trong Schema. Nếu có errors, sửa từng trường được liệt kê rồi gửi lại.",
                "401" => "Đăng nhập lại và cập nhật JWT.",
                "403" => "Kiểm tra vai trò và quyền trên dữ liệu.",
                "404" => "Kiểm tra mã và sự tồn tại của tài nguyên.",
                "409" => "Dữ liệu bị trùng hoặc trạng thái đã thay đổi. Đọc lại trước khi gửi.",
                "422" => "Đọc title và code trong ProblemDetails nếu có. Kiểm tra điều kiện nghiệp vụ và trạng thái hiện tại trước khi gửi lại.",
                "429" => "Đợi trước khi gửi lại.",
                _ => response.Description
            };
        }
    }
}
