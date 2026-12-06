using CodeSwitchLabel.Services.Audio;
using CodeSwitchLabel.Services.Abstractions;
using CodeSwitchLabel.Services.Dtos;

namespace CodeSwitchLabel.Services.Reviews;

public static class ReviewChecklist
{
    public const string CurrentVersion = "1";

    public static IReadOnlyList<ReviewChecklistItemDto> Items { get; } =
    [
        new("transcript_match", "Audio khớp transcript", "Nghe đủ câu; lời nói khớp transcript gốc.", true),
        new("language_tags", "Nhãn ngôn ngữ đúng", "Gắn [en] theo cụm từ tiếng Anh có nghĩa trong ngữ cảnh. Từ Việt, từ mượn quen dùng, tên riêng và mã phòng giữ [vi] trừ khi đang được dùng như cụm tiếng Anh.", true),
        new("audio_qc", "Âm thanh đạt QC", "Đạt ngưỡng thời lượng, âm lượng, clipping và khoảng lặng hiển thị bên dưới.", true),
        new("speech_clarity", "Phát âm rõ", "Nghe rõ từng từ, không bị nuốt hoặc mất âm.", false),
        new("background_noise", "Không có tạp âm gây nhiễu", "Không có tiếng nền che khuất lời nói.", false),
        new("pronunciation", "Phát âm đầy đủ", "Không bỏ, thêm hoặc phát âm sai từ trong transcript.", false)
    ];

    public static IReadOnlySet<string> MachineItemIds { get; } =
        Items.Where(item => item.MachineCheckable).Select(item => item.Id).ToHashSet(StringComparer.Ordinal);

    public static ReviewChecklistDto Build(IEnumerable<SystemConfigDto> config)
    {
        var settings = RecordingQcSettings.From(config);
        return new ReviewChecklistDto(
            CurrentVersion,
            Items,
            new ReviewChecklistThresholdsDto(
                settings.MinDurationSec,
                settings.MaxDurationSec,
                settings.MaxLeadingSilenceSec,
                settings.MaxTrailingSilenceSec,
                settings.SilenceNoiseDb,
                settings.SilenceMinDurationSec,
                settings.MinMeanVolumeDb,
                settings.MaxPeakDb));
    }
}
