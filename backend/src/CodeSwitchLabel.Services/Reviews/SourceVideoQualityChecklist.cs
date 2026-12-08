using CodeSwitchLabel.Services.Common;
using CodeSwitchLabel.Services.Dtos;

namespace CodeSwitchLabel.Services.Reviews;

public static class SourceVideoQualityChecklist
{
    public const string CurrentVersion = "1";

    public static IReadOnlyList<SourceVideoQualityCriterionDto> Items { get; } =
    [
        new("transcript_match", "Transcript khớp video", "Không bỏ, thêm hoặc nghe sai từ."),
        new("timing_alignment", "Mốc thời gian đúng", "Mỗi câu bắt đầu và kết thúc đúng vị trí trong video."),
        new("complete_coverage", "Đủ nội dung", "Không bỏ sót câu hoặc đoạn lời nói cần gán nhãn."),
        new("language_tags", "Nhãn ngôn ngữ đúng", "Nhãn vi/en và ranh giới chuyển ngôn ngữ đúng theo từng từ."),
        new("language_policy", "Chính sách nhất quán", "Tên riêng và từ mượn được xử lý nhất quán theo ngữ cảnh.")
    ];

    public static void ValidatePartial(string? version, IReadOnlyDictionary<string, bool?>? results)
    {
        if (version is null && results is null) return;
        if (!string.Equals(version, CurrentVersion, StringComparison.Ordinal))
            throw new ConflictException("source_video_checklist_changed", "Checklist video đã được cập nhật.");

        var allowed = Items.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        if (results is null || results.Keys.Any(key => !allowed.Contains(key)))
            throw new UnprocessableException(
                "source_video_checklist_invalid", "Kết quả checklist có tiêu chí không hợp lệ.");
    }

    public static void ValidateForApproval(string? version, IReadOnlyDictionary<string, bool?>? results)
    {
        ValidatePartial(version, results);
        var required = Items.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        if (results is null || results.Count != required.Count ||
            required.Any(id => !results.TryGetValue(id, out var value) || value != true))
        {
            throw new UnprocessableException(
                "source_video_checklist_incomplete",
                "Chỉ duyệt được video khi mọi tiêu chí chất lượng đều được xác nhận đạt.");
        }
    }
}
