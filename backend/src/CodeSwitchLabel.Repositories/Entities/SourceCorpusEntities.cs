using CodeSwitchLabel.Repositories.Enums;

namespace CodeSwitchLabel.Repositories.Entities;

/// <summary>
/// Một video YouTube được đưa vào corpus hội thoại. Tách khỏi bảng recording vì corpus
/// lưu cả đoạn hội thoại dài, không ép về cặp câu [cs, vi].
/// </summary>
public class SourceVideo
{
    public long SourceVideoId { get; set; }
    public string YoutubeUrl { get; set; } = string.Empty;
    public string? YoutubeVideoId { get; set; }
    public string? Title { get; set; }
    public decimal? DurationSec { get; set; }

    /// <summary>Đường dẫn cố định tới file WAV nguồn trong kho lưu trữ.</summary>
    public string? AudioKey { get; set; }

    public string? Transcript { get; set; }
    public SourceVideoStatus Status { get; set; }
    public string? ErrorMessage { get; set; }
    public Guid? ProcessingToken { get; set; }
    public DateTimeOffset? HeartbeatAt { get; set; }
    public DateTimeOffset? NextRetryAt { get; set; }
    public int Attempts { get; set; }

    public long SubmittedBy { get; set; }
    public long? ClaimedBy { get; set; }
    public DateTimeOffset? ClaimExpiresAt { get; set; }
    public long? TranscriptAssignedTo { get; set; }
    public long? LabelsAssignedTo { get; set; }
    public long? TranscriptReviewedBy { get; set; }
    public DateTimeOffset? TranscriptReviewedAt { get; set; }
    public long? LabelsReviewedBy { get; set; }
    public DateTimeOffset? LabelsReviewedAt { get; set; }
    public string? QualityChecklistVersion { get; set; }
    public string? QualityChecklistResults { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public AppUser Submitter { get; set; } = null!;
    public AppUser? ClaimedByUser { get; set; }
    public AppUser? TranscriptAssignedReviewer { get; set; }
    public AppUser? LabelsAssignedReviewer { get; set; }
    public AppUser? TranscriptReviewer { get; set; }
    public AppUser? LabelsReviewer { get; set; }
    public ICollection<SourceSegment> Segments { get; set; } = [];
}

public sealed class LabelRetry
{
    public long SourceSegmentId { get; set; }
    public string Stage { get; set; } = "initial";
    public string InputHash { get; set; } = "";
    public DateTimeOffset NextAttemptAt { get; set; }
    public int Attempts { get; set; }
    public string LastError { get; set; } = "no_valid_answer";
    public Guid? LeaseId { get; set; }
    public DateTimeOffset? LeaseUntil { get; set; }
}

/// <summary>Một câu đã tách từ transcript, kèm ranh giới thời gian do Reviewer chốt.</summary>
public class SourceSegment
{
    public LabelRetry? PendingRetry { get; set; }
    public long SourceSegmentId { get; set; }
    public long SourceVideoId { get; set; }
    public int Position { get; set; }
    public decimal StartSec { get; set; }
    public decimal EndSec { get; set; }
    public string Text { get; set; } = string.Empty;
    public string? TaggedText { get; set; }

    /// <summary>Alignment từng từ do LLM trả cho câu này, dạng JSONB. Chỉ dùng nội bộ.</summary>
    public string? Alignment { get; set; }

    /// <summary>llm, rules_fallback, or reviewer.</summary>
    public string? LabelSuggestionSource { get; set; }
    public string[]? LabelModels { get; set; }
    public bool LabelNeedsReview { get; set; } = true;

    /// <summary>Nhãn ngôn ngữ của câu: "vi", "en", hoặc null khi Reviewer chưa gán.</summary>
    public string? Language { get; set; }

    public long? TranscriptReviewedBy { get; set; }
    public long? LabelsReviewedBy { get; set; }

    /// <summary>Đường dẫn clip WAV đã cắt, chỉ có sau khi duyệt thành công.</summary>
    public string? ClipKey { get; set; }

    public SourceVideo Video { get; set; } = null!;
}

/// <summary>
/// Phiếu bầu vai trò của một từ không dấu do LLM xác nhận. Từ chỉ được áp dụng khi
/// một vai trò đạt ít nhất 2 phiếu và chiếm đa số tuyệt đối.
/// </summary>
public class LearnedWord
{
    public string Word { get; set; } = string.Empty;
    public int ViVotes { get; set; }
    public int EnVotes { get; set; }
    public int NameVotes { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
