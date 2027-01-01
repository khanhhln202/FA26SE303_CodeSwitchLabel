using System.ComponentModel.DataAnnotations;
using CodeSwitchLabel.Repositories.Enums;

namespace CodeSwitchLabel.Services.Dtos;

public record TranslationSuggestion(string Source, string Target, string? TranscriptSpan = null, string? Replacement = null);
public record TranslationCheck(string Source, string Target, bool? FitsContext, string? Alternative);

public record SegmentLabelAuditDto(long SourceSegmentId, int Position, int EnglishOccurrences,
    int DistinctEnglishWords, bool SavedAlignmentComplete, bool CheckedAlignmentComplete,
    bool AlignmentAgrees, int[] DisputedTokenIndices, string[] DisputedSources, bool Confirmed,
    bool IsPreview = false, IReadOnlyList<TranslationCheck>? TranslationChecks = null);

public record SubmitSourceVideoRequest
{
    /// <summary>Một video YouTube, không phải playlist. Link dạng watch, youtu.be hoặc shorts đều nhận.</summary>
    [Required(ErrorMessage = "Phải nhập link YouTube.")]
    [StringLength(1024)]
    public string YoutubeUrl { get; init; } = string.Empty;
}

/// <summary>Một câu do Reviewer chốt. Thứ tự trong mảng chính là thứ tự trong video.</summary>
public record SourceSegmentInput
{
    [Range(0, 1_000_000)]
    public decimal StartSec { get; init; }

    [Range(0, 1_000_000)]
    public decimal EndSec { get; init; }

    [Required, StringLength(2000)]
    public string Text { get; init; } = string.Empty;

    /// <summary>"vi" hoặc "en"; để trống khi chưa gán nhãn.</summary>
    [StringLength(8)]
    public string? Language { get; init; }
}

public record SaveSourceSegmentsRequest
{
    [Required]
    public List<SourceSegmentInput> Segments { get; init; } = [];
}

public enum SourceVideoReviewStage
{
    Transcript,
    Labels,
    Combined
}

public record SourceSegmentLabelInput
{
    [Range(1, int.MaxValue)]
    public int Position { get; init; }

    [StringLength(8)]
    public string? Language { get; init; }

    /// <summary>Optional inline language tags such as [vi] and [en] edited by the labels reviewer.</summary>
    [StringLength(2000)]
    public string? TaggedText { get; init; }

    /// <summary>Optional transcript edits; required when adding a new position.</summary>
    [StringLength(2000)]
    public string? Text { get; init; }

    [Range(0, 1_000_000)]
    public decimal? StartSec { get; init; }

    [Range(0, 1_000_000)]
    public decimal? EndSec { get; init; }

    public List<AlignmentItem>? Alignment { get; init; }
}

public record SaveSourceSegmentLabelsRequest
{
    [Required]
    public List<SourceSegmentLabelInput> Segments { get; init; } = [];
}

/// <summary>Toàn bộ nội dung duyệt một lượt: transcript và nhãn cho từng câu.</summary>
public record CombinedSourceSegmentInput
{
    [Range(1, int.MaxValue)]
    public int Position { get; init; }

    [Range(0, 1_000_000)]
    public decimal StartSec { get; init; }

    [Range(0, 1_000_000)]
    public decimal EndSec { get; init; }

    [Required, StringLength(2000)]
    public string Text { get; init; } = string.Empty;

    [StringLength(8)]
    public string? Language { get; init; }

    [StringLength(2000)]
    public string? TaggedText { get; init; }

    public List<AlignmentItem>? Alignment { get; init; }
}

public record SaveCombinedSourceVideoReviewRequest
{
    [Required]
    public List<CombinedSourceSegmentInput> Segments { get; init; } = [];

    [StringLength(32)]
    public string? ChecklistVersion { get; init; }

    public Dictionary<string, bool?>? ChecklistResults { get; init; }
}

public record ApproveCombinedSourceVideoReviewRequest
{
    [Required, StringLength(32)]
    public string ChecklistVersion { get; init; } = string.Empty;

    [Required]
    public Dictionary<string, bool?> ChecklistResults { get; init; } = [];
}

public record SetSourceSegmentProgressRequest
{
    public SourceVideoReviewStage Stage { get; init; }
    public bool Completed { get; init; }
}

public record SourceSegmentDto(
    long SourceSegmentId,
    int Position,
    decimal StartSec,
    decimal EndSec,
    string Text,
    string? Language,
    string? TaggedText = null,
    long? TranscriptReviewedBy = null,
    long? LabelsReviewedBy = null,
    string? LabelSuggestionSource = null,
    bool LabelNeedsReview = true,
    IReadOnlyList<AlignmentItem>? Alignment = null)
{
    public IReadOnlyList<TranslationSuggestion> TranslationSuggestions { get; init; } = [];

    /// <summary>Segment đã được đánh dấu hoàn tất ở bước transcript bởi reviewer được phân công.</summary>
    public bool TranscriptCompleted => TranscriptReviewedBy is not null;

    /// <summary>Segment đã được đánh dấu hoàn tất ở bước gán nhãn bởi reviewer được phân công.</summary>
    public bool LabelsCompleted => LabelsReviewedBy is not null;
}

public record SourceSegmentGapDto(decimal StartSec, decimal EndSec);

public record SourceVideoDto(
    long SourceVideoId,
    string YoutubeUrl,
    string? Title,
    decimal? DurationSec,
    SourceVideoStatus Status,
    string? ErrorMessage,
    int Attempts,
    string? AudioUrl,
    DateTimeOffset? AudioUrlExpiresAt,
    string? Transcript,
    IReadOnlyList<SourceSegmentDto> Segments,
    long SubmittedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ApprovedAt,
    long? TranscriptAssignedTo,
    long? LabelsAssignedTo,
    long? TranscriptReviewedBy,
    DateTimeOffset? TranscriptReviewedAt,
    long? LabelsReviewedBy,
    DateTimeOffset? LabelsReviewedAt,
    IReadOnlyList<SourceSegmentGapDto>? UncoveredGaps = null,
    string? QualityChecklistVersion = null,
    IReadOnlyDictionary<string, bool?>? QualityChecklistResults = null)
{
    public int SegmentCount => Segments.Count;
}

public record SourceVideoQualityCriterionDto(
    string Id, string Title, string Guidance);

public record SourceVideoQualityChecklistDto(
    string Version, IReadOnlyList<SourceVideoQualityCriterionDto> Items);

public record SourceVideoQualityCriterionSummaryDto(
    string Id, string Title, int Passed, int Failed, int Unanswered);

public record SourceVideoQualitySummaryDto(
    string ChecklistVersion, int VideosWithChecklist,
    IReadOnlyList<SourceVideoQualityCriterionSummaryDto> Criteria);

public record SourceVideoLabelEvaluationExample(
    [Required, StringLength(2000)] string Text,
    [Required, StringLength(8000)] string GoldTaggedText,
    [Required, StringLength(8000)] string SecondReviewerTaggedText,
    bool IsAmbiguous = false);

public record SourceVideoLabelEvaluationRequest
{
    [Required, MinLength(1), MaxLength(200)]
    public List<SourceVideoLabelEvaluationExample> Examples { get; init; } = [];
}

public record SourceVideoLabelLanguageMetric(
    string Label, int Support, decimal Precision, decimal Recall, decimal F1);

public record SourceVideoLabelGroupMetric(
    string Group, int Segments, int Tokens, decimal MacroF1, decimal ExactSegmentMatchRate,
    IReadOnlyList<SourceVideoLabelLanguageMetric> Languages);

public record SourceVideoLabelEvaluationDto(
    int Segments, int Tokens, decimal InterAnnotatorKappa,
    SourceVideoLabelGroupMetric Llm, SourceVideoLabelGroupMetric RuleBaseline,
    IReadOnlyList<SourceVideoLabelGroupMetric> ByGroup);

public record AssignSourceVideoReviewerRequest
{
    [Range(1, long.MaxValue)]
    public long ReviewerId { get; init; }

    [Required]
    public SourceVideoReviewStage Stage { get; init; }
}

public record SourceVideoListItem(
    long SourceVideoId,
    string YoutubeUrl,
    string? Title,
    decimal? DurationSec,
    SourceVideoStatus Status,
    string? ErrorMessage,
    int Attempts,
    int SegmentCount,
    string SubmitterName,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ApprovedAt,
    long? TranscriptAssignedTo,
    long? LabelsAssignedTo);
