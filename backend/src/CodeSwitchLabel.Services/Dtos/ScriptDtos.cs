using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using CodeSwitchLabel.Repositories.Enums;

namespace CodeSwitchLabel.Services.Dtos;

/// <summary>
/// Một dòng trong file input_text.json của giảng viên. Tên trường giữ nguyên dạng snake_case
/// của file, nên không đổi tên nếu chưa đổi file.
/// </summary>
public record ImportScriptItem
{
    /// <summary>Mã trong file, ví dụ 2110000. Chỉ dùng 3 chữ số đầu; mã thật do database sinh.</summary>
    [JsonPropertyName("id")]
    public string? Id { get; init; }

    [JsonPropertyName("domain")]
    public string Domain { get; init; } = string.Empty;

    [JsonPropertyName("cs_transcript")]
    public string CsTranscript { get; init; } = string.Empty;

    [JsonPropertyName("vi_equivalent")]
    public string ViEquivalent { get; init; } = string.Empty;

    [JsonPropertyName("alignment")]
    public List<AlignmentItem> Alignment { get; init; } = [];

    /// <summary>Cảnh báo lệch nghĩa do LLM sinh khi nhập .txt; file JSON không gửi trường này.</summary>
    [JsonIgnore]
    public string? SemanticWarning { get; init; }
}

public record AlignmentItem
{
    [JsonPropertyName("source")]
    public string Source { get; init; } = string.Empty;

    [JsonPropertyName("source_lang")]
    public string SourceLang { get; init; } = "en";

    [JsonPropertyName("target")]
    public string Target { get; init; } = string.Empty;

    [JsonPropertyName("target_lang")]
    public string TargetLang { get; init; } = "vi";

    /// <summary>semantic_equivalent, proper_noun…</summary>
    [JsonPropertyName("relation")]
    public string Relation { get; init; } = "semantic_equivalent";

    public static IReadOnlyList<AlignmentItem>? Deserialize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try { return JsonSerializer.Deserialize<List<AlignmentItem>>(value); }
        catch (JsonException) { return null; }
    }
}

public record ImportSkippedDto(string? Id, string Code, string Reason);

public record ImportResultDto(
    long? BatchId,
    string BatchName,
    string FileName,
    int Imported,
    IReadOnlyList<string> ScriptIds,
    IReadOnlyList<ImportSkippedDto> Skipped);

public record ImportBatchCountsDto(
    int Available,
    int InTask,
    int Recorded,
    int Locked);

public record ImportBatchDto(
    long BatchId,
    string BatchName,
    string FileName,
    int ScriptCount,
    long ImportedBy,
    DateTimeOffset CreatedAt,
    string? Domain = null,
    string? MergedInto = null,
    ImportBatchCountsDto? Counts = null);

public record MergeImportBatchesRequest
{
    [Required(ErrorMessage = "Chọn ít nhất 2 đợt để gộp.")]
    [MinLength(2, ErrorMessage = "Chọn ít nhất 2 đợt để gộp.")]
    public List<long> BatchIds { get; init; } = [];

    [Required(ErrorMessage = "Đặt tên cho đợt mới.")]
    [StringLength(200)]
    public string BatchName { get; init; } = string.Empty;
}

public record ImportBatchDetailDto(
    long BatchId,
    string BatchName,
    string FileName,
    int ScriptCount,
    long ImportedBy,
    DateTimeOffset CreatedAt,
    IReadOnlyList<string> ScriptIds,
    string? Domain, string? MergedInto, ImportBatchCountsDto Counts);

public record BatchScriptQuery : PageRequest
{
    [StringLength(200)]
    public string? Query { get; init; }

    [RegularExpression("(?i)^(all|available|inTask|recorded|locked|waiting|pendingReview)$")]
    public string? Group { get; init; }
}

public record BatchAudioDto(string RecordingId, SentenceVariant Variant, RecordingStatus Status,
    long SpeakerId, long? TaskId, decimal DurationSec, DateTimeOffset RecordedAt);

public record ImportBatchScriptDto(
    string ScriptId,
    string CsContent,
    string ViContent,
    ScriptStatus Status,
    string InventoryStatus,
    string Domain,
    DateTimeOffset CreatedAt,
    long? TaskId,
    string? TaskName,
    string? SpeakerName,
    string? ReviewerName,
    string? ErrorReason,
    IReadOnlyList<ImportBatchScriptEventDto> History, IReadOnlyList<BatchAudioDto> Recordings);

public record ImportBatchScriptEventDto(
    DateTimeOffset At,
    string Type,
    string? Actor,
    string Details);

/// <param name="ImportBatchId">Mã lô nhập câu (nếu câu được nhập từ file).</param>
/// <param name="BatchName">Tên lô nhập câu.</param>
/// <param name="WaveId">Mã đợt (wave) mà câu thuộc về (nếu có).</param>
/// <param name="WaveName">Tên đợt (wave) mà câu thuộc về.</param>
public record ScriptListItemDto(
    string ScriptId,
    string CsContent,
    string CsPlain,
    string ViContent,
    string ViPlain,
    ScriptStatus Status,
    string Domain,
    int WordCount,
    int EnWordCount,
    DateTimeOffset CreatedAt,
    long? ImportBatchId,
    string? BatchName,
    long? WaveId,
    string? WaveName);

/// <param name="CsPlain">Câu chen tiếng Anh đã bỏ nhãn — dùng để hiển thị cho người đọc.</param>
public record ScriptDetailDto(
    string ScriptId,
    string CsContent,
    string CsPlain,
    string ViContent,
    string ViPlain,
    IReadOnlyList<AlignmentItem> Alignment,
    ScriptStatus Status,
    string Domain,
    int WordCount,
    int EnWordCount,
    long CreatedBy,
    long? ImportBatchId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<ScriptReviewDto> Reviews,
    string? SemanticWarning);

public record ScriptReviewDto(
    long ScriptReviewId,
    long UserId,
    ScriptReviewAction Action,
    string? ErrorReasonCode,
    string? EditedCsContent,
    string? EditedViContent,
    string? Comment,
    DateTimeOffset ReviewedAt);

/// <param name="RemainingVariants">Biến thể người đọc còn nợ: cả hai, hoặc chỉ một nếu đã thu dở.</param>
public record NextScriptDto(
    string ScriptId,
    string CsContent,
    string CsPlain,
    string ViContent,
    string ViPlain,
    string Domain,
    int WordCount,
    int EnWordCount,
    IReadOnlyList<SentenceVariant> RemainingVariants,
    RecordingGuidanceDto Guidance,
    IReadOnlyList<AlignmentItem> Alignment,
    string? SemanticWarning);

/// <param name="MaxLeadingSilenceSec">Khoảng lặng đầu tối đa; vượt mức này là trượt kiểm tra tự động.</param>
/// <param name="MaxTrailingSilenceSec">Khoảng lặng cuối tối đa; vượt mức này là trượt kiểm tra tự động.</param>
public record RecordingGuidanceDto(
    decimal MinDurationSec,
    decimal MaxDurationSec,
    decimal MaxLeadingSilenceSec,
    decimal MaxTrailingSilenceSec);

/// <summary>Toàn bộ gói câu cố định mà một Speaker nhận trong một task thu âm.</summary>
public record SpeakerTaskScriptListDto(
    long TaskId,
    string? Description,
    DateTimeOffset? Deadline,
    RecordingGuidanceDto Guidance,
    IReadOnlyList<SpeakerTaskScriptItemDto> Items,long? ParentTaskId=null,string? ChildKind=null,string? Stage=null);

public record SpeakerTaskScriptItemDto(
    long TaskScriptId,
    string ScriptId,
    SpeakerScriptStatus Status,
    string CsContent,
    string CsPlain,
    string ViContent,
    string ViPlain,
    string Domain,
    int WordCount,
    int EnWordCount,
    IReadOnlyList<AlignmentItem> Alignment,
    string? SemanticWarning,
    IReadOnlyList<SpeakerTakeDto> Variants,
    bool PronunciationFlagged,
    IReadOnlyList<RetakeFeedback>? RetakeReasons = null);

public record RetakeFeedback(string Code, string? Comment);

/// <summary>Bản thu đang hiệu lực của một biến thể; null nghĩa là Speaker chưa thu biến thể đó.</summary>
public record SpeakerTakeDto(
    SentenceVariant Variant,
    string? RecordingId,
    RecordingStatus? Status,
    DateTimeOffset? RecordedAt);

/// <summary>Cặp câu thô cần gán nhãn tự động — LLM nếu đã cấu hình, ngược lại dùng luật.</summary>
public record AutoLabelRequest
{
    [Required(ErrorMessage = "Thiếu câu trộn Việt–Anh.")]
    [StringLength(1000, MinimumLength = 3)]
    public string CsRaw { get; init; } = string.Empty;

    [Required(ErrorMessage = "Thiếu câu thuần Việt tương đương.")]
    [StringLength(1000, MinimumLength = 3)]
    public string ViRaw { get; init; } = string.Empty;
}

/// <summary>
/// Gửi một trong hai dạng: cặp đã gắn nhãn (CsContent/ViContent + Alignment) hoặc cặp thô
/// (CsRaw/ViRaw). Cặp thô thắng nếu gửi cả hai; khi đó backend tự gán nhãn và bỏ qua Alignment.
/// </summary>
public record CreateScriptRequest
{
    /// <summary>Câu chen tiếng Anh, PHẢI có nhãn: [vi]Em nên [en]scan [vi]tài liệu này.</summary>
    [StringLength(1000, MinimumLength = 3)]
    public string? CsContent { get; init; }

    /// <summary>Câu thuần Việt tương đương, cũng có nhãn: [vi]Em nên quét tài liệu này.</summary>
    [StringLength(1000, MinimumLength = 3)]
    public string? ViContent { get; init; }

    /// <summary>Câu trộn Việt–Anh thô, chưa có nhãn. Gửi kèm ViRaw để backend tự gán nhãn.</summary>
    [StringLength(1000, MinimumLength = 3)]
    public string? CsRaw { get; init; }

    /// <summary>Câu thuần Việt thô tương đương. Gửi kèm CsRaw để backend tự gán nhãn.</summary>
    [StringLength(1000, MinimumLength = 3)]
    public string? ViRaw { get; init; }

    [Required(ErrorMessage = "Phải chọn chủ đề.")]
    public string? Domain { get; init; }

    /// <summary>
    /// Task contribution nhận câu này. Bỏ trống với câu nhập/import/tạo tay.
    /// Gửi kèm thì người gửi phải đang nhận task contribution còn hạn.
    /// </summary>
    public long? TaskId { get; init; }

    [StringLength(1000)]
    public string? Comment { get; init; }

    /// <summary>Quan hệ Anh–Việt, vào chữ số thứ ba của mã script. Bỏ trống là dịch trực tiếp.</summary>
    public ScriptRelation? Relation { get; init; }

    public List<AlignmentItem> Alignment { get; init; } = [];
}

/// <summary>
/// Sửa nội dung một cặp câu đang chờ duyệt. Khác <see cref="ReviewScriptRequest"/> ở chỗ
/// không kèm kết quả duyệt: sửa xong câu vẫn nằm ở Chờ duyệt để còn sửa tiếp.
/// </summary>
public record UpdateScriptContentRequest
{
    /// <summary>Câu chen tiếng Anh, PHẢI có nhãn: [vi]Em nên [en]scan [vi]tài liệu này.</summary>
    [Required(ErrorMessage = "Thiếu câu chen tiếng Anh.")]
    [StringLength(1000, MinimumLength = 3)]
    public string CsContent { get; init; } = string.Empty;

    /// <summary>Câu thuần Việt tương đương, cũng có nhãn.</summary>
    [Required(ErrorMessage = "Thiếu câu thuần Việt tương đương.")]
    [StringLength(1000, MinimumLength = 3)]
    public string ViContent { get; init; } = string.Empty;

    /// <summary>
    /// Ánh xạ lại từ tiếng Anh. Bỏ trống thì giữ nguyên alignment cũ; gửi lên thì phải phủ đủ
    /// số từ tiếng Anh và không được đổi quan hệ Anh–Việt — cả hai đều nằm trong mã câu.
    /// </summary>
    public List<AlignmentItem>? Alignment { get; init; }
}

public record ReviewScriptRequest
{
    [Required(ErrorMessage = "Phải chọn kết quả duyệt.")]
    public ScriptReviewAction? Action { get; init; }

    /// <summary>Bắt buộc khi Action = Edited. Sửa là sửa CẢ CẶP, đúng ràng buộc của lược đồ.</summary>
    [StringLength(1000, MinimumLength = 3)]
    public string? EditedCsContent { get; init; }

    [StringLength(1000, MinimumLength = 3)]
    public string? EditedViContent { get; init; }

    /// <summary>
    /// Ánh xạ lại từ tiếng Anh khi sửa. Bỏ trống thì giữ nguyên alignment cũ; gửi lên thì phải phủ
    /// đủ số từ tiếng Anh và không được đổi quan hệ Anh–Việt (quan hệ nằm trong mã câu).
    /// </summary>
    [JsonPropertyName("editedAlignment")]
    public List<AlignmentItem>? EditedAlignment { get; init; }

    /// <summary>Bắt buộc khi Action = Rejected. Lấy mã từ GET /api/script-error-reasons.</summary>
    [StringLength(50)]
    public string? ErrorReasonCode { get; init; }

    [StringLength(1000)]
    public string? Comment { get; init; }
}

/// <summary>Người đóng góp câu, hiện ở cột trái màn hình duyệt.</summary>
public record ContributorDto(long UserId, string FullName);

/// <summary>Vì sao chưa duyệt được câu này; <c>None</c> là bấm vào duyệt được ngay.</summary>
public enum ContributionBlocker
{
    None,

    /// <summary>Task Manager đã chia câu này vào lô của người khác.</summary>
    AssignedToOtherTask
}

/// <summary>
/// Một câu chờ duyệt trong danh sách của Reviewer.
///
/// Không kèm alignment: danh sách dài mà mỗi lần chỉ xem một câu, nên bấm vào dòng nào thì
/// gọi <c>GET /api/scripts/{id}</c> lấy đầy đủ cho khung bên phải.
/// </summary>
public record ContributionReviewItemDto(
    string ScriptId,
    string CsContent,
    string CsPlain,
    string ViContent,
    string ViPlain,
    string Domain,
    DateTimeOffset CreatedAt,
    ContributorDto Contributor,
    ContributionBlocker Blocker)
{
    /// <summary>Bấm vào duyệt hay từ chối được ngay không.</summary>
    public bool CanReview => Blocker == ContributionBlocker.None;
    public string? Comment { get; init; }
}

public record ContributionSearchRequest : PageRequest
{
    public string? Domain { get; init; }
    /// <summary>Bỏ qua câu đang nằm trong lô của người khác.</summary>
    public bool OnlyReviewable { get; init; }

    /// <summary>Lọc theo nhiệm vụ đóng góp. Bỏ trống để lấy từ kho tự do.</summary>
    [Range(1, long.MaxValue)]
    public long? TaskId { get; init; }
}

public record ScriptSearchRequest : PageRequest
{
    public bool ReviewedOnly { get; init; }
    public ScriptStatus? Status { get; init; }
    public string? Domain { get; init; }
    public string? Keyword { get; init; }

    /// <summary>Lọc theo mã lô nhập câu.</summary>
    public long? ImportBatchId { get; init; }

    /// <summary>Lọc theo mã đợt (wave).</summary>
    public long? WaveId { get; init; }
}

public record ReasonDto(short ReasonId, string ReasonCode, string? Category, string? Description, bool IsActive);

/// <summary>Kết quả duyệt của MỘT câu trong `POST /api/scripts/import/batches/{batchId}/validate`.</summary>
/// <param name="ScriptId">Mã câu.</param>
/// <param name="Code">Mã lỗi nghiệp vụ khi câu không được duyệt (ví dụ `reviewer_domain_required`, `text_review_already_done`).</param>
/// <param name="Message">Lý do đọc được, tiếng Việt.</param>
public record BatchValidateScriptOutcomeDto(string ScriptId, string Code, string Message);

/// <summary>Phản hồi của `POST /api/scripts/import/batches/{batchId}/validate` (TEAM_022).</summary>
/// <param name="BatchId">Mã batch nhập.</param>
/// <param name="AcceptedCount">Số câu được duyệt đạt (`Accepted`).</param>
/// <param name="Failures">Các câu KHÔNG được duyệt, kèm lý do. Các câu đã duyệt KHÔNG bị rollback khi câu khác bị chặn.</param>
public record BatchValidateResultDto(long BatchId, int AcceptedCount, IReadOnlyList<BatchValidateScriptOutcomeDto> Failures);

/// <summary>
/// Yêu cầu đóng góp cặp câu mới (Type = contribution) hoặc báo lỗi cặp câu đã có (Type = report).
/// Dùng cho POST /api/speaker/scripts/submit.
/// </summary>
public record ContributeOrReportRequest(
    string Type,
    string? CsContent,
    string? ViContent,
    string? Domain,
    List<AlignmentItem>? Alignment,
    long? TaskId,
    string? ScriptId,
    string? ErrorReasonCode,
    string? Comment, long? TaskScriptId=null, string? RequestId=null);

/// <summary>Kết quả của POST /api/speaker/scripts/submit.</summary>
public record UnifiedContributionResult(
    string ScriptId,
    string Type,
    string Status,
    DateTimeOffset CreatedAt,
    IReadOnlyList<ScriptListItemDto>? ReplacementScripts = null, long? ReplacementTaskScriptId=null,
    int? ReserveRemaining=null, int? MissingQty=null, long? ProposalId=null, bool Merged=false);

/// <summary>
/// Một mục trong hàng đợi chờ của Reviewer, thống nhất giữa đóng góp (contribution) và báo lỗi (report).
/// Dùng cho GET /api/reviewer/pending-items.
/// </summary>
public record PendingItemDto(
    string ScriptId,
    string Type,
    string Status,
    string CsContent,
    string ViContent,
    string Domain,
    DateTimeOffset CreatedAt,
    ContributorDto Contributor,
    ContributionBlocker Blocker)
{
    public bool CanReview => Blocker == ContributionBlocker.None;
    public string? Comment { get; init; }
    public long? TaskId { get; init; }
}
