using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace CodeSwitchLabel.Api.Infrastructure;

/// <summary>
/// Tên các nhóm endpoint trên Swagger, đặt theo thuật ngữ của đề bài và tên bảng trong lược đồ.
/// Controller dùng các hằng số này thay vì gõ tay chuỗi: gõ sai một chữ là Swagger lặng lẽ sinh thêm một nhóm mới.
/// </summary>
public static class ApiTags
{
    public const string Health = "01. Health — Tình trạng dịch vụ";
    public const string Authentication = "02. Authentication — Xác thực";
    public const string Account = "03. Account — Tài khoản và đồng thuận";
    public const string Scripts = "06. Scripts — Cặp câu";
    public const string Speaker = "10. Speaker — Thu âm và đóng góp";
    public const string Rounds = "11. Speaker Rounds — Đợt đăng ký";
    public const string RejectionReasons = "21. Rejection Reasons — Danh mục lý do";
    public const string SystemConfiguration = "22. System Configuration — Cấu hình hệ thống";
    public const string Recordings = "12. Recordings — Bản ghi âm";
    public const string Reviews = "13. Recording Review — Duyệt ghi âm";
    public const string ReviewerReports = "14. Reviewer Reports — Báo cáo duyệt";
    public const string TextReview = "15. Text Review — Duyệt văn bản";
    public const string Tasks = "08. Tasks — Nhiệm vụ";
    public const string Coordination = "09. Task Coordination — Điều phối nhiệm vụ";
    public const string Waves = "04. Waves — Đợt thu thập";
    public const string RecordingBatches = "05. Recording Batches & Pools — Lô và kho câu";
    public const string ManagerWarehouse = "07. Task Manager Warehouse — Kho giao việc";
    public const string Datasets = "18. Datasets & Exports — Bộ dữ liệu và xuất tệp";
    public const string Statistics = "19. Dashboard & Statistics — Thống kê";
    public const string Users = "20. Users — Quản lý người dùng";
    public const string AiReview = "17. AI Review — Duyệt tự động";
    public const string Llm = "23. LLM Usage — Cấu hình và sử dụng LLM";
    public const string SourceCorpus = "16. Source Corpus — Video nguồn";

    // OpenAPI nhóm các HTTP method chung đường dẫn. Giữ các thao tác cùng tài nguyên cạnh nhau.
    private static readonly string[] Workflow =
    [
        // Tình trạng dịch vụ
        "health",
        "ready",
        // Xác thực
        "api/auth/register-speaker",
        "api/auth/login",
        "api/auth/google",
        "api/auth/me",
        "api/auth/consent",
        // Tài khoản và đồng thuận
        "api/me",
        "api/me/password",
        "api/me/domains",
        "api/me/speaker-profile",
        "api/consent",
        "api/consent/{version}",
        "api/me/consent",
        "api/me/consent/document",
        "api/admin/consent-documents",
        "api/admin/users/{userId}/consent.pdf",
        "api/admin/users/{userId}/consent/document",
        // Đợt thu thập
        "api/waves/available-scripts",
        "api/waves",
        "api/waves/from-domain-pool",
        "api/waves/import",
        "api/waves/{id}",
        "api/waves/{id}/scripts",
        "api/waves/{id}/recording-task",
        "api/waves/{id}/assign",
        "api/waves/{id}/dashboard",
        "api/waves/merge",
        "api/waves/{id}/tasks/{taskId}",
        // Lô và kho câu
        "api/free-batches",
        "api/free-batches/{id}",
        "api/free-batches/{id}/scripts",
        "api/free-batches/contribution-pool",
        "api/free-batches/domain-pools",
        "api/free-batches/domain-pools/{domain}/scripts",
        "api/free-batches/task-pools",
        "api/free-batches/task-pools/{taskId}/scripts",
        "api/admin/free-batches",
        "api/admin/free-batches/merge",
        "api/admin/recording-batches",
        "api/admin/recording-batches/{id}",
        "api/admin/recording-batches/{id}/scripts",
        "api/admin/recording-batches/{id}/fill",
        "api/admin/recording-batches/{id}/fill-from-free-batches",
        "api/admin/recording-batches/merge",
        // Cặp câu
        "api/scripts",
        "api/scripts/{id}",
        "api/scripts/auto-label",
        "api/scripts/contribute",
        "api/scripts/import",
        "api/scripts/import/jobs",
        "api/scripts/import/jobs/{jobId}",
        "api/scripts/import/batches",
        "api/scripts/import/batches/{batchId}",
        "api/scripts/import/batches/{batchId}/scripts",
        "api/scripts/import/batches/{batchId}/validate",
        "api/scripts/import/batches/merge",
        "api/scripts/{id}/deactivate",
        "api/scripts/{id}/reactivate",
        // Kho giao việc
        "api/task-manager/source-videos",
        "api/task-manager/source-videos/{id}",
        "api/task-manager/waves/{id}/scripts",
        // Nhiệm vụ
        "api/task-manager/overview",
        "api/task-manager/text-queue/stats",
        "api/tasks/people",
        "api/tasks/assignable-users",
        "api/tasks/assignable-videos",
        "api/tasks/recording-review/minimum-reviewers",
        "api/tasks",
        "api/tasks/contribution-review",
        "api/tasks/recording-review",
        "api/tasks/{id}",
        "api/tasks/{id}/wave",
        "api/tasks/{id}/items",
        "api/tasks/{id}/text-items",
        "api/tasks/{id}/videos",
        "api/tasks/{id}/assign",
        "api/tasks/{id}/assignments",
        "api/tasks/by-assignee",
        "api/tasks/{id}/assign/{userId}",
        "api/tasks/{id}/items/{itemId}",
        "api/tasks/{id}/cancel",
        // Điều phối nhiệm vụ
        "api/tasks/{id}/coordination",
        "api/tasks/{id}/contribution-schedule",
        "api/tasks/{id}/recording-schedule",
        "api/tasks/{id}/advance",
        "api/tasks/{id}/reserve",
        "api/tasks/{id}/children",
        // Thu âm và đóng góp
        "api/speaker/tasks/{taskId}/scripts",
        "api/speaker/scripts/next",
        "api/speaker/tasks/{taskId}/scripts/{scriptId}/pronunciation-flag",
        "api/speaker/tasks/{taskId}/scripts/{scriptId}/skip",
        "api/speaker/scripts/{scriptId}/skip",
        "api/speaker/scripts/{scriptId}/proposals",
        "api/speaker/scripts/contribute",
        "api/speaker/scripts/submit",
        "api/speaker/progress",
        "api/speaker/stats",
        "api/speaker/recordings/history",
        "api/speaker/recordings/rejected",
        "api/speaker/contributions/history",
        "api/speaker/proposals/history",
        // Đợt đăng ký
        "api/speaker/rounds/current",
        "api/speaker/rounds/upcoming",
        "api/speaker/rounds/{waveId}/register",
        "api/speaker/rounds/{waveId}/leaderboard",
        "api/speaker/rounds/{waveId}/registration",
        // Bản ghi âm
        "api/recordings",
        "api/recordings/{id}",
        "api/recordings/{id}/audio-url",
        "api/admin/recordings",
        "api/admin/recordings/filters",
        "api/admin/recordings/summary",
        "api/recordings/{id}/reject-audio",
        "api/recordings/{id}/discard-pair",
        // Duyệt ghi âm
        "api/reviewer/review-checklist",
        "api/reviewer/tasks",
        "api/reviewer/tasks/{taskId}",
        "api/reviewer/tasks/{taskId}/recordings",
        "api/reviewer/recordings/next",
        "api/reviewer/recordings/{id}",
        "api/recordings/{id}/reviews",
        // Báo cáo duyệt
        "api/reviewer/progress",
        "api/reviewer/stats/totals",
        "api/reviewer/stats/reject-reasons",
        "api/reviewer/stats/top-rejected-sentences",
        "api/reviewer/stats/top-rejected-speakers",
        "api/reviewer/history/recordings",
        "api/reviewer/history/contributions",
        // Duyệt văn bản
        "api/reviewer/pending-items",
        "api/reviewer/contributions",
        "api/reviewer/tasks/{id}/contributions",
        "api/reviewer/scripts/next",
        "api/scripts/{id}/review",
        "api/reviewer/proposals",
        "api/reviewer/proposals/{id}/draft",
        "api/reviewer/proposals/{id}/resolve",
        // Video nguồn
        "api/source-videos/upload",
        "api/source-videos",
        "api/source-videos/{id}",
        "api/admin/source-videos",
        "api/admin/source-videos/{id}/retry",
        "api/admin/source-videos/{id}/segments/{segmentId}/audit",
        "api/admin/source-videos/{id}/reviewer",
        "api/reviewer/source-videos/checklist",
        "api/reviewer/source-videos/next",
        "api/reviewer/source-videos/{id}/segments",
        "api/reviewer/source-videos/{id}/segments/{segmentId}/progress",
        "api/reviewer/source-videos/{id}/approve-transcript",
        "api/reviewer/source-videos/{id}/suggest-labels",
        "api/reviewer/source-videos/{id}/labels",
        "api/reviewer/source-videos/{id}/review",
        "api/reviewer/source-videos/{id}/approve",
        "api/reviewer/source-videos/{id}/approve-combined",
        "api/admin/source-video-quality",
        "api/admin/source-video-quality/evaluate",
        "api/admin/source-videos/{id}/export",
        "api/admin/source-corpus/export",
        // Duyệt tự động
        "api/admin/asr/diagnostics",
        "api/ai-review/pending",
        "api/ai-review/run",
        "api/recordings/{id}/ai-review",
        "api/recordings/{id}/ai-review-pair",
        // Bộ dữ liệu và xuất tệp
        "api/datasets",
        "api/datasets/{id}",
        "api/datasets/{id}/release",
        "api/datasets/{id}/download",
        "api/datasets/export",
        "api/admin/jobs",
        "api/admin/jobs/{id}/download",
        "api/datasets/{id}/archive",
        // Thống kê
        "api/admin/dashboard",
        "api/admin/statistics/waves",
        "api/admin/statistics/speakers",
        "api/admin/statistics/reviewers",
        "api/admin/statistics/rejection-reasons",
        // Quản lý người dùng
        "api/users",
        "api/users/speakers",
        "api/users/{id}",
        "api/users/{id}/role",
        "api/users/{id}/domains",
        "api/users/{id}/reset-password",
        "api/users/{id}/lock",
        "api/users/{id}/unlock",
        // Danh mục lý do
        "api/rejection-reasons",
        "api/script-error-reasons",
        // Cấu hình hệ thống
        "api/config",
        "api/config/{key}",
        "api/admin/config/{key}",
        "api/config/topics",
        "api/admin/domains",
        "api/admin/domains/{code}",
        // Cấu hình và sử dụng LLM
        "api/llm/configs",
        "api/llm/models",
        "api/llm/configs/{id}/key",
        "api/llm/test",
        "api/llm/test-all",
        "api/llm/usage",
    ];

    private static readonly Dictionary<string, int> Positions = Workflow
        .Select((path, index) => (path, index)).ToDictionary(x => x.path, x => x.index);

    public static string Order(string? path) =>
        $"{Positions.GetValueOrDefault(path ?? "", int.MaxValue):D10}/{path}";

    public static string Guide(string? tag) => tag switch
    {
        Health => "Kiểm tra PostgreSQL trước, sau đó kiểm tra cả kho tệp bằng /ready.",
        Authentication => "Dùng login hoặc google, sao chép accessToken vào Authorize rồi gọi me để xác nhận danh tính và role.",
        Account => "Đọc phiên bản consent hiện hành trước khi ký. Kiểm tra lại bản đã lưu trong me/consent.",
        Waves => "Kiểm tra số câu khả dụng, tạo hoặc nhập đợt, lấy waveId để xem câu và phân công. Theo dõi tiến độ qua dashboard.",
        RecordingBatches => "Tra lô và danh sách câu trước khi bổ sung hoặc gộp. Đọc lại lô đích để kiểm tra số câu.",
        Scripts => "Tạo từng cặp hoặc nhập theo lô. Khi nhập nền, lưu jobId để tra tiến độ rồi dùng batchId kiểm tra các câu đã nhập.",
        ManagerWarehouse => "Xem danh sách video và chi tiết theo ID, hoặc tra các câu của đợt trước khi tạo nhiệm vụ.",
        Tasks => "Kiểm tra người và dữ liệu có thể giao. Tạo nhiệm vụ, lấy taskId, thêm nội dung và phân công. Quản lý kiểm tra tải công việc qua by-assignee.",
        Coordination => "Đọc coordination và lịch hiện tại. Kiểm tra tiến độ trước khi chuyển giai đoạn, cấp câu dự phòng hoặc tạo nhiệm vụ con.",
        Speaker => "Lấy câu trong gói nhiệm vụ hoặc scripts/next. Dùng scriptId để nộp âm thanh ở Recordings hoặc báo vấn đề. Kiểm tra lịch sử sau khi gửi.",
        Rounds => "Xem đợt hiện tại và sắp mở, chọn waveId để đăng ký. Chỉ hủy khi muốn rút đăng ký.",
        Recordings => "Dùng cùng scriptId cho hai bản CodeSwitching và PureVietnamese. Lưu recordingId từng bản để xem chi tiết và lấy audio-url mới khi link hết hạn.",
        Reviews => "Đọc checklist, chọn nhiệm vụ hoặc lấy bản tiếp theo. Nghe đúng recordingId trước khi gửi đánh giá và xem lại kết quả.",
        ReviewerReports => "Xem tiến độ và tổng hợp, sau đó đối chiếu lý do từ chối với lịch sử duyệt của từng loại dữ liệu.",
        TextReview => "Xem hàng đợi, lấy câu tiếp theo và gửi quyết định theo scriptId. Với đề xuất, dùng proposalId để lưu nháp hoặc chốt.",
        SourceCorpus => "Gửi video, kiểm tra xử lý và phân công. Người duyệt đối chiếu checklist, transcript và nhãn trước khi xác nhận. Kiểm tra chất lượng trước khi xuất.",
        AiReview => "Xem hàng đợi trước khi chạy theo lô. Khi phân tích riêng, phân biệt một bản với cả cặp và tra lại kết quả theo recordingId.",
        Datasets => "Kiểm tra nội dung theo datasetId trước khi phát hành. Phân biệt tải tệp, lưu trữ và xóa bộ dữ liệu.",
        Statistics => "Bắt đầu từ dashboard, sau đó so sánh các báo cáo theo cùng phạm vi dữ liệu.",
        Users => "Tra tài khoản trước khi tạo mới. Dùng userId để kiểm tra vai trò và lĩnh vực sau khi cập nhật.",
        RejectionReasons => "Chọn đúng danh mục cho âm thanh hoặc văn bản. Dùng mã trả về khi gửi lý do.",
        SystemConfiguration => "Đọc giá trị theo key trước khi cập nhật và tra lại sau khi lưu. Dùng topics để lấy danh mục lĩnh vực.",
        Llm => "Kiểm tra cấu hình và model, thử từng kết nối trước khi thử toàn bộ. Xem usage để kiểm tra hạn mức.",
        _ => ""
    };

    /// <summary>Thứ tự các nhóm trên Swagger, kèm một dòng mô tả hiện cạnh tên nhóm.</summary>
    public static readonly IReadOnlyList<(string Name, string Description)> Ordered =
    [
        (Health, "/health kiểm tra PostgreSQL. /ready kiểm tra thêm quyền truy cập kho âm thanh"),
        (Authentication, "Đăng nhập, xem tài khoản đang đăng nhập"),
        (Account, "Tài khoản của chính mình: đổi mật khẩu, hồ sơ người đọc"),
        (Waves, "Đợt thu thập: gom các nhiệm vụ cùng kế hoạch. Nhiệm vụ độc lập có thể để trống waveId"),
        (RecordingBatches, "Kho câu ghi âm: xem đợt, lịch sử từng câu, gộp đợt và lấy câu từ kho tự do"),
        (Scripts, "Kho cặp câu: nhập file, theo dõi job nhập và quản lý câu"),
        (ManagerWarehouse, "Task Manager xem video nguồn và câu sẵn sàng giao của đợt"),
        (Tasks, "Tạo, chia và theo dõi nhiệm vụ ghi âm, đóng góp, duyệt và video"),
        (Coordination, "Đọc lịch và tiến độ trước khi chuyển giai đoạn, cấp câu dự phòng hoặc giao việc bổ sung"),
        (Speaker, "Xem gói câu, báo lỗi hoặc bỏ qua câu, đóng góp và xem tiến độ"),
        (Rounds, "Tìm đợt đang mở, đăng ký hoặc hủy đăng ký và xem bảng xếp hạng"),
        (Recordings, "Nộp bản ghi CS và VI, tra cứu và lấy link nghe"),
        (Reviews, "Hàng đợi, checklist, kết quả và lịch sử duyệt bản ghi"),
        (ReviewerReports, "Theo dõi tiến độ, phân tích lý do từ chối và tra lịch sử duyệt âm thanh, văn bản"),
        (TextReview, "Hàng đợi, đề xuất sửa câu và quyết định duyệt câu đóng góp"),
        (SourceCorpus, "Gửi link YouTube, sửa transcript, xác nhận nhãn và xuất hội thoại"),
        (AiReview, "Máy duyệt bản ghi: so transcript ASR với văn bản, bỏ phiếu hoặc bỏ quyền"),
        (Datasets, "Quản lý, phát hành và xuất bộ dữ liệu"),
        (Statistics, "Số liệu tổng quan và chất lượng dữ liệu"),
        (Users, "Quản lý tài khoản và phân quyền"),
        (RejectionReasons, "Danh mục lý do từ chối bản ghi và lý do lỗi câu"),
        (SystemConfiguration, "Tham số hệ thống, đổi được khi đang chạy"),
        (Llm, "Hạn mức và thời điểm thử lại của các mô hình gán nhãn")
    ];
}

/// <summary>
/// Swashbuckle tự xếp các nhóm theo thứ tự chữ cái, nên trước đây phải đánh số "0 · …", "1 · …" để giữ thứ tự —
/// mà "10 · …" vẫn bị xếp chen giữa nhóm 1 và nhóm 2. Filter này xếp đúng theo <see cref="ApiTags.Ordered"/>
/// và gắn mô tả cho từng nhóm. Nhóm nào quên khai báo ở đó thì xuống cuối, xếp theo tên.
/// </summary>
public sealed class ApiTagsDocumentFilter : IDocumentFilter
{
    private static readonly Dictionary<string, int> Position =
        ApiTags.Ordered.Select((tag, index) => (tag.Name, index)).ToDictionary(x => x.Name, x => x.index);

    private static readonly Dictionary<string, string> Descriptions =
        ApiTags.Ordered.ToDictionary(x => x.Name, x => x.Description);

    public void Apply(OpenApiDocument swaggerDoc, DocumentFilterContext context)
    {
        if (swaggerDoc.Tags is null) return;

        foreach (var tag in swaggerDoc.Tags)
        {
            if (tag.Name is not null && Descriptions.TryGetValue(tag.Name, out var description))
            {
                tag.Description = $"{description}.\n\n**Luồng nghiệp vụ** — {ApiTags.Guide(tag.Name)}";
            }
        }

        // Tags là một ISet: dùng SortedSet với bộ so sánh riêng thì thứ tự được bảo đảm,
        // không phụ thuộc vào thứ tự chèn phần tử.
        swaggerDoc.Tags = new SortedSet<OpenApiTag>(swaggerDoc.Tags, Comparer<OpenApiTag>.Create(Compare));
    }

    private static int Compare(OpenApiTag? a, OpenApiTag? b)
    {
        var byPosition = PositionOf(a).CompareTo(PositionOf(b));
        return byPosition != 0 ? byPosition : string.CompareOrdinal(a?.Name, b?.Name);
    }

    private static int PositionOf(OpenApiTag? tag) =>
        tag?.Name is not null && Position.TryGetValue(tag.Name, out var index) ? index : int.MaxValue;
}
