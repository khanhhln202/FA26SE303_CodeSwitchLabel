using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;

namespace CodeSwitchLabel.Services.Abstractions;

/// <summary>Gán nhãn [vi]/[en] cho một cặp câu thô và đối chiếu cả nhãn lẫn alignment trong lượt gọi riêng.</summary>
public interface ILabelingService
{
    /// <summary>False khi thiếu Llm:Endpoint hoặc Llm:Model.</summary>
    bool IsConfigured { get; }

    /// <summary>
    /// Trả về câu đã chèn nhãn và alignment cho từng từ tiếng Anh.
    /// Ném <see cref="Common.UnprocessableException"/> mã `llm_failed`/`llm_parse_error`
    /// khi gọi hoặc đọc kết quả thất bại.
    /// </summary>
    Task<LabeledPair> LabelAsync(string csRaw, string viRaw, CancellationToken ct = default);

    /// <summary>
    /// Bỏ dấu câu trước khi gán nhãn, áp dụng luật ngôn ngữ và kiểm tra kết quả trong một lượt riêng. Câu cần người duyệt kiểm tra có cảnh báo trong kết quả.
    /// </summary>
    Task<LabeledPair> AutoLabelAsync(
        string csRaw, string viRaw, CancellationToken ct = default,
        IReadOnlyDictionary<string, LearnedWordRole>? learnedWords = null, CancellationToken modelBudget = default);

    /// <summary>Chèn nhãn [vi]/[en] và trả alignment từng từ cho mỗi segment video.</summary>
    Task<IReadOnlyList<VideoTaggedSegment>> TagVideoSegmentsAsync(
        IReadOnlyList<string> segments, CancellationToken ct = default);
}

/// <summary>Một segment video đã gắn nhãn, kèm alignment để luật học từ ngữ.</summary>
public record VideoTaggedSegment
{
    internal string[]? LabelModels { get; init; }
    public bool NeedsReview { get; init; } = true;
    public string Tagged { get; init; } = string.Empty;

    /// <summary>Rỗng khi LLM không trả alignment; không làm hỏng lần gán nhãn.</summary>
    public List<AlignmentItem> Alignment { get; init; } = [];
}

/// <summary>Câu đã gán nhãn và alignment tương ứng, sẵn sàng đưa vào luồng import hiện có.</summary>
/// <param name="SemanticWarning">Cảnh báo cần kiểm tra nhãn tự động hoặc sự tương đương nghĩa của cặp câu.</param>
public record LabeledPair(string CsTagged, List<AlignmentItem> Alignment, string? SemanticWarning = null, bool HasUncertainLanguage = false)
{
    internal string[]? LabelModels { get; init; }
}
