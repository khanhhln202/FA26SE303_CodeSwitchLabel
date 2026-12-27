using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using CodeSwitchLabel.Repositories.Enums;

namespace CodeSwitchLabel.Repositories.Entities;

public class ImportBatch
{
    public long BatchId { get; set; }
    public long ImportedBy { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string BatchName { get; set; } = string.Empty;

    /// <summary>Đếm số CẶP CÂU nhập được, không phải số dòng trong file.</summary>
    public int ScriptCount { get; set; }

    public long? MergedIntoBatchId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public AppUser Importer { get; set; } = null!;
    public ImportBatch? MergedIntoBatch { get; set; }
    public ICollection<Script> Scripts { get; set; } = [];
}

public class ScriptImportJob
{
    public int Attempts { get; set; }
    public DateTimeOffset AvailableAt { get; set; }
    public Guid? ClaimId { get; set; }
    public long JobId { get; set; }
    public long SubmittedBy { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string FileKey { get; set; } = string.Empty;
    public string? BatchName { get; set; }
    public string? Domain { get; set; }
    public long? WaveId { get; set; }
    public string? InitialWaveVersion { get; set; }
    public int? BufferQty { get; set; }
    public string Status { get; set; } = "Queued";
    public int Total { get; set; }
    public int Processed { get; set; }
    public string? ResultJson { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public AppUser Submitter { get; set; } = null!;
}

public class FreeBatch
{
    public long FreeBatchId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Domain { get; set; }
    public long CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? MigratedAt { get; set; }

    public AppUser Creator { get; set; } = null!;
    public ICollection<FreeBatchScript> Scripts { get; set; } = [];
    public ICollection<FreeBatchSource> Sources { get; set; } = [];
}

public class FreeBatchSource
{
    public long FreeBatchSourceId { get; set; }
    public long FreeBatchId { get; set; }
    public long? SourceFreeBatchId { get; set; }
    public long? SourceWaveId { get; set; }

    public FreeBatch Batch { get; set; } = null!;
    public FreeBatch? SourceFreeBatch { get; set; }
    public Wave? SourceWave { get; set; }
}

public class FreeBatchScript
{
    public long FreeBatchId { get; set; }
    public string ScriptId { get; set; } = string.Empty;
    public DateTimeOffset AddedAt { get; set; }

    public FreeBatch Batch { get; set; } = null!;
    public Script Script { get; set; } = null!;
}

/// <summary>
/// Một CẶP CÂU: bản chen tiếng Anh và bản thuần Việt tương đương.
/// Khoá chính là chuỗi có nghĩa, do hàm fn_generate_script_id của database sinh ra:
/// s_ + 9 chữ số cũ hoặc s_ + 12 chữ số mới (3 chữ số nghĩa + 9 chữ số thứ tự).
/// Chữ số 1 = số từ tiếng Anh, chữ số 2 = chủ đề, chữ số 3 = quan hệ Anh–Việt;
/// 9 chữ số cuối là bộ đếm tuần tự của tổ hợp đó (câu có > 2 từ tiếng Anh dùng bộ đếm chung).
/// </summary>
public class Script
{
    public string ScriptId { get; set; } = string.Empty;

    /// <summary>Câu chen tiếng Anh, GIỮ NGUYÊN nhãn [vi]/[en] như file nhập.</summary>
    public string CsContent { get; set; } = string.Empty;

    /// <summary>Câu thuần Việt tương đương, cũng giữ nhãn.</summary>
    public string ViContent { get; set; } = string.Empty;

    public ScriptStatus Status { get; set; }
    public int WordCount { get; set; }
    public int EnWordCount { get; set; }
    public string Domain { get; set; } = string.Empty;
    public long CreatedBy { get; set; }

    /// <summary>
    /// Cảnh báo của AI khi hai câu lệch nghĩa; NULL = không có cảnh báo. Xóa khi
    /// nội dung được sửa vì cảnh báo cũ không còn đúng với câu mới.
    /// </summary>
    public string? SemanticWarning { get; set; }

    public string? ContributorComment { get; set; }

    /// <summary>Null nghĩa là nhập tay từng câu, không qua file.</summary>
    public long? ImportBatchId { get; set; }

    /// <summary>Task contribution nhận câu này; null với câu nhập/import/tạo tay.</summary>
    public long? ContributionTaskId { get; set; }

    /// <summary>Chiến dịch nhập câu này; null với câu nhập độc lập.</summary>
    public long? WaveId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public AppUser Creator { get; set; } = null!;
    public ImportBatch? ImportBatch { get; set; }
    public Wave? Wave { get; set; }
    public ICollection<ScriptWord> Words { get; set; } = [];
    public ICollection<ScriptReview> Reviews { get; set; } = [];
    public ICollection<Recording> Recordings { get; set; } = [];

    /// <summary>các lượt câu này đã đi qua hàng đợi chung.</summary>
    public ICollection<ScriptQueue> QueueRows { get; set; } = [];

    /// <summary>các đề xuất (báo lỗi / đề xuất sửa) Speaker gửi cho câu này.</summary>
    public ICollection<ScriptProposal> Proposals { get; set; } = [];

    public ICollection<TaskScript> TaskScripts { get; set; } = [];
    public ICollection<FreeBatchScript> FreeBatchMemberships { get; set; } = [];
}

/// <summary>
/// Một từ tiếng Anh nằm trong script.cs_content, kèm nghĩa tiếng Việt tương ứng và cách chúng
/// liên hệ với nhau. Đúng một dòng cho mỗi từ tiếng Anh; từ nào không có dòng thì là tiếng Việt.
/// Số dòng phải khớp script.en_word_count và chữ số 3 của mã script, do trigger defer của
/// database kiểm tra lúc COMMIT (trg_script_word_consistency).
/// </summary>
public class ScriptWord
{
    public string ScriptId { get; set; } = string.Empty;

    /// <summary>Vị trí 1-based của từ tiếng Anh trong cs_content.</summary>
    public short WordPosition { get; set; }

    /// <summary>Từ tiếng Anh đúng như viết trong cs_content.</summary>
    public string EnWord { get; set; } = string.Empty;

    /// <summary>Nghĩa tiếng Việt tương ứng; bằng en_word khi là danh từ riêng.</summary>
    public string ViWord { get; set; } = string.Empty;

    public ScriptWordRelation Relation { get; set; } = ScriptWordRelation.SemanticEquivalent;

    public Script Script { get; set; } = null!;
}

public class ScriptErrorReason
{
    public short ReasonId { get; set; }
    public string ReasonCode { get; set; } = string.Empty;
    public string? Description { get; set; }
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>
/// Một dòng hàng đợi: câu này đang chờ ở chặng nào và ai đang giữ.
/// TEAM_010 — hàng được TRIGGER tạo, không phải service: mọi đường ghi vào bảng
/// script (kể cả SQL thẳng) đều tự sinh hàng, nên không đường nào lọt được việc duyệt.
///
/// EnqueuedAt là mốc FIFO. ClaimExpiresAt giữ câu có chủ trong một khoảng thời gian:
/// người mở câu rồi đóng tab không giữ nó vĩnh viễn.
/// </summary>
public class ScriptQueue
{
    // EF chỉ tự nhận khoá chính theo tên `Id` hoặc `<TênLớp>Id`; `QueueId` không khớp
    // nên phải chỉ đích danh, nếu không model validation đòi HasNoKey.
    [Key]
    public long QueueId { get; set; }

    public string ScriptId { get; set; } = string.Empty;
    public QueueStage Stage { get; set; }
    public DateTimeOffset EnqueuedAt { get; set; }
    public QueueState State { get; set; }

    public long? ClaimedBy { get; set; }
    public DateTimeOffset? ClaimedAt { get; set; }
    public DateTimeOffset? ClaimExpiresAt { get; set; }

    /// <summary>Task duyệt văn bản đã giao câu này cho ai. Null = nằm trong hàng đợi chung.</summary>
    public long? TaskId { get; set; }

    public Script Script { get; set; } = null!;
    public AppUser? ClaimedByUser { get; set; }
    public WorkTask? Task { get; set; }
}

/// <summary>
/// Một lượt duyệt nội dung. Sửa câu thì phải sửa CẢ CẶP — ràng buộc của lược đồ
/// bắt buộc có đủ hai nội dung mới khi action là edited.
/// </summary>
public class ScriptReview
{
    public long ScriptReviewId { get; set; }
    public string ScriptId { get; set; } = string.Empty;
    public long UserId { get; set; }
    public short? ErrorReasonId { get; set; }
    public ScriptReviewAction Action { get; set; }
    public string? EditedCsContent { get; set; }
    public string? EditedViContent { get; set; }
    public string? Comment { get; set; }
    public DateTimeOffset ReviewedAt { get; set; }

    public Script Script { get; set; } = null!;
    public AppUser User { get; set; } = null!;
    public ScriptErrorReason? ErrorReason { get; set; }
}

/// <summary>
/// đề xuất của Speaker trên một câu ĐÃ duyệt nội dung — báo lỗi (Report) hoặc
/// kèm bản sửa (Edit). Hàng chờ của Reviewer chính là các dòng đang Pending của bảng này.
///
/// Chỉ áp dụng cho câu chưa có bản ghi âm nào, và mỗi câu tối đa MỘT đề xuất chờ —
/// hai bất biến đó do trigger của database giữ (fn_script_proposal_guard,
/// uq_script_proposal_pending), không phải service.
/// Đề xuất đang chờ chặn nộp bản ghi để tránh dùng nội dung cũ.
/// </summary>
public class ScriptProposal
{
    public long? AssignedReviewerId { get; set; }
    public List<ScriptReportOccurrence> Reports { get; set; } = [];
    public long ProposalId { get; set; }
    public string ScriptId { get; set; } = string.Empty;
    public long ProposerId { get; set; }
    public ProposalKind Kind { get; set; }

    /// <summary>Bắt buộc khi Kind = Report: lý do lỗi, lấy từ script_error_reason.</summary>
    public short? ErrorReasonId { get; set; }

    public string? Comment { get; set; }

    /// <summary>Bản sửa đề xuất — bắt buộc khi Kind = Edit, sửa là sửa cả CẶP.</summary>
    public string? ProposedCsContent { get; set; }
    public string? ProposedViContent { get; set; }

    /// <summary>
    /// Lời giải Anh–Việt của bản sửa, lưu dạng JSONB đúng như client gửi lên (mảng AlignmentItem).
    /// Null nghĩa là giữ nguyên các dòng script_word hiện có của câu.
    /// </summary>
    public string? ProposedAlignment { get; set; }

    /// <summary>
    /// Bản nháp Reviewer lưu trên máy chủ trước khi chốt. Duyệt đề xuất dùng bản nháp này
    /// (hoặc `applied*` của request cũ, được lưu vào đây luôn) — không dựa vào state trình duyệt.
    /// </summary>
    public string? DraftCsContent { get; set; }
    public string? DraftViContent { get; set; }
    public string? DraftAlignment { get; set; }
    public long? DraftSavedBy { get; set; }
    public DateTimeOffset? DraftSavedAt { get; set; }

    public ProposalStatus Status { get; set; }

    /// <summary>FK tới app_user; NULL khi câu bị loại và đề xuất tự đóng.</summary>
    public long? DecidedBy { get; set; }

    /// <summary>The recording-task item credited when the Speaker reported this script.</summary>
    public long? ReportTaskScriptId { get; set; }

    /// <summary>The review task credited when a Reviewer resolves this report.</summary>
    public long? ReviewTaskId { get; set; }

    public DateTimeOffset? DecidedAt { get; set; }
    public string? DecisionNote { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public Script Script { get; set; } = null!;
    public AppUser Proposer { get; set; } = null!;

    /// <summary>Null khi câu bị loại khỏi kho và đề xuất tự đóng (fn_script_proposal_close_on_script).</summary>
    public AppUser? DecidedByUser { get; set; }

    public ScriptErrorReason? ErrorReason { get; set; }
    public TaskScript? ReportTaskScript { get; set; }
    public WorkTask? ReviewTask { get; set; }
}
