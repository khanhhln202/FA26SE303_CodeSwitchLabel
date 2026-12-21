using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace CodeSwitchLabel.Api.Infrastructure;

/// <summary>
/// Tên các nhóm endpoint trên Swagger, đặt theo thuật ngữ của đề bài và tên bảng trong lược đồ.
/// Controller dùng các hằng số này thay vì gõ tay chuỗi: gõ sai một chữ là Swagger lặng lẽ sinh thêm một nhóm mới.
/// </summary>
public static class ApiTags
{
    public const string Health = "Health";
    public const string Authentication = "Authentication";
    public const string Account = "Account";
    public const string Scripts = "Scripts";
    public const string Speaker = "Speaker";
    public const string Rounds = "Speaker Rounds";
    public const string RejectionReasons = "Rejection Reasons";
    public const string SystemConfiguration = "System Configuration";
    public const string Recordings = "Recordings";
    public const string Reviews = "Recording Review";
    public const string ReviewerReports = "Reviewer Reports";
    public const string TextReview = "Text Review";
    public const string Tasks = "Tasks";
    public const string Coordination = "Task Coordination";
    public const string Waves = "Waves";
    public const string RecordingBatches = "Recording Batches & Pools";
    public const string ManagerWarehouse = "Task Manager Warehouse";
    public const string Datasets = "Datasets & Exports";
    public const string Statistics = "Dashboard & Statistics";
    public const string Users = "Users";
    public const string AiReview = "AI Review";
    public const string Llm = "LLM Usage";
    public const string SourceCorpus = "Source Corpus";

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
                tag.Description = description;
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
